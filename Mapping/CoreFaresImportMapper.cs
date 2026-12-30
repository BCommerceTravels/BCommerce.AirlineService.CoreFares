using System.Globalization;
using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;
using BCommerce.Shared.Models;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>What Import PNR gets for a CoreFares booking: the itinerary, one numbered ticket per passenger, and their fare rows.</summary>
    internal sealed record CoreFaresImport(FlightItinerary Itinerary, Ticket[] Tickets, List<SegmentPTCDetail> FareRows);

    /// <summary>
    /// Maps a CoreFares GetBooking answer for Import PNR (design doc §7k). Only a Ticketed booking with a number for every
    /// passenger is imported; anything else is refused with a reason the agent can act on, never imported half-done.
    /// Amounts are RAW supplier currency (<c>RateOfExchange = 1</c>, real <c>SupplierCurrency</c>): the Airline API converts
    /// them once, as for search. Each passenger's paid baggage is part of CoreFares' total, so it is carried in its tax; the
    /// passengers must add up to <c>totalFare</c>, or the booking is refused (it is never imported at a guessed price).
    /// </summary>
    internal static class CoreFaresImportMapper
    {
        internal const string NotTicketedMessage = "CoreFares shows this booking as booked but not ticketed. Only ticketed CoreFares bookings can be imported.";
        internal const string NotBookedMessagePrefix = "CoreFares shows this booking as";
        internal const string StillMovingMessagePrefix = "CoreFares is still processing this booking";
        internal const string NoFlightsMessage = "CoreFares returned no readable flights for this booking, so it can't be imported.";
        internal const string NoPassengersMessage = "CoreFares returned no readable passengers for this booking, so it can't be imported.";
        internal const string NoFareMessage = "CoreFares returned no fare or currency for this booking, so it can't be imported.";
        internal const string TotalMismatchMessage = "The CoreFares passenger fares do not add up to the booking total, so it can't be imported. Please contact support.";
        internal const string TicketsMissingMessage = "CoreFares has not issued a ticket number for every passenger of this booking yet, so it can't be imported. Please try again later.";

        private const string TicketedSegmentStatus = "Ticketed";
        private const string Child = "CHD";
        private const string ChildAlias = "CNN";
        private const string Infant = "INF";
        private const string Male = "M";
        private const string Female = "F";
        private const int OutboundGroup = 0;
        private const int ReturnGroup = 1;
        private const int FlightProductTypeId = 1;

        public static CoreFaresImport? Map(CoreFaresBooking booking, CoreFaresImportBooking details, Func<string?, Airport> resolveAirport,
            string? agentCurrency, out string refusal)
        {
            refusal = StatusRefusal(booking.Flight?.Status) ?? string.Empty;
            if (refusal.Length > 0)
            {
                return null;
            }

            var segments = Segments(details.Flight, booking.Flight?.AirBaggageDetails, resolveAirport);
            var passengers = Passengers(details.FlightPassengerList);
            var fare = details.Flight?.Fares?.FirstOrDefault(f => f != null);
            refusal = segments == null ? NoFlightsMessage
                : passengers == null ? NoPassengersMessage
                : string.IsNullOrWhiteSpace(fare?.BranchCurrency) ? NoFareMessage
                : string.Empty;
            if (refusal.Length > 0)
            {
                return null;
            }

            if (!Price(passengers!, details.FlightPassengerList!, fare!, agentCurrency, details.Flight?.TotalFare))
            {
                refusal = TotalMismatchMessage;
                return null;
            }

            var itinerary = Itinerary(booking, segments!, passengers!);
            var tickets = CoreFaresTicketMapper.Map(itinerary, booking);
            if (tickets.Tickets.Length == 0 || tickets.WithoutNumber > 0)
            {
                refusal = TicketsMissingMessage;
                return null;
            }

            return new CoreFaresImport(itinerary, tickets.Tickets, tickets.Tickets.SelectMany(t => t.PtcDetail).ToList());
        }

        /// <summary>Null for Ticketed; otherwise why the booking can't be imported now.</summary>
        internal static string? StatusRefusal(string? status)
        {
            string shown = status?.Trim() ?? string.Empty;
            return CoreFaresBookingStatus.PhaseOf(shown) switch
            {
                CoreFaresBookingPhase.Ticketed => null,
                CoreFaresBookingPhase.Held => NotTicketedMessage,
                CoreFaresBookingPhase.NotBooked => $"{NotBookedMessagePrefix} {shown}, so it can't be imported.",
                _ => $"{StillMovingMessagePrefix} (status {(shown.Length == 0 ? "unknown" : shown)}). Please import it once it is ticketed."
            };
        }

        private static FlightItinerary Itinerary(CoreFaresBooking booking, FlightInfo[] segments, FlightPassenger[] passengers)
        {
            string bookingId = booking.BookingId.ToString(CultureInfo.InvariantCulture);
            string airline = Code(booking.Flight?.ValidatingCarrier) is { Length: > 0 } validating ? validating : segments[0].Airline;
            var outbound = segments.Where(s => s.Group == OutboundGroup).DefaultIfEmpty(segments[0]).ToList();
            return new FlightItinerary
            {
                PNR = CoreFaresBookingMapper.PnrOf(booking) ?? bookingId,
                SupplierLocatorCode = bookingId,
                TicketAdvisory = booking.ReferenceNumber?.Trim() ?? string.Empty,
                FlightBookingSource = BookingSource.CoreFares,
                SupplierName = BookingSource.CoreFares.ToString(),
                BookingStatusId = (int)BookingStatus.Ticketed,
                Ticketed = true,
                IsLCC = booking.Flight?.IsLcc == true,
                ValidatingAirlineCode = airline,
                AirlineCode = airline,
                Origin = segments[0].Origin?.CityCode,
                Destination = outbound[^1].Destination?.CityCode,
                TravelDate = segments[0].DepartureTime,
                CreatedOn = DateTime.UtcNow,
                FareType = CoreFaresConstants.DefaultFareType,
                ProductTypeId = FlightProductTypeId,
                ProductType = ProductType.Flight,
                BookingMode = BookingMode.Auto,
                // As at search: CoreFares gives no refund flag the import could trust.
                NonRefundable = true,
                ImportPnrStatus = ImportBookingFlowStatus.NoStatus,
                Segments = segments,
                Passenger = passengers
            };
        }

        /// <summary>The booked flights (outbound group 0, return group 1), or null when one has no airports or times.</summary>
        internal static FlightInfo[]? Segments(CoreFaresImportFlight? flight, List<CoreFaresBaggage>? baggage, Func<string?, Airport> resolveAirport)
        {
            var booked = flight?.Segments ?? new List<CoreFaresImportSegment>();
            if (booked.Count == 0 || booked.Any(s => !IsReadable(s)))
            {
                return null;
            }

            var groups = booked.GroupBy(s => s.IsReturn == true ? ReturnGroup : OutboundGroup).OrderBy(g => g.Key).ToList();
            var segments = new List<FlightInfo>(booked.Count);
            foreach (var group in groups)
            {
                var legs = group.ToList();
                string journeyPair = Code(legs[0].Origin) + Code(legs[^1].Destination);
                for (int i = 0; i < legs.Count; i++)
                {
                    segments.Add(Segment(legs[i], group.Key, i, legs.Count, booked.IndexOf(legs[i]) + 1,
                        CoreFaresSearchResultMapper.FindAdultBaggage(baggage, Code(legs[i].Origin) + Code(legs[i].Destination), journeyPair), resolveAirport));
                }
            }

            return segments.ToArray();
        }

        private static bool IsReadable(CoreFaresImportSegment segment) =>
            Code(segment.Origin).Length > 0 && Code(segment.Destination).Length > 0
            && ParseDate(segment.DepartureDateTime) != null && ParseDate(segment.ArrivalDateTime) != null;

        private static FlightInfo Segment(CoreFaresImportSegment leg, int group, int index, int legCount, int position, CoreFaresBaggage? allowance,
            Func<string?, Airport> resolveAirport)
        {
            string marketing = Code(leg.MarketingAirline);
            var duration = ParseMinutes(leg.JourneyDuration);
            return new FlightInfo
            {
                Group = group,
                SegmentId = index,
                FareInfoKey = position.ToString(CultureInfo.InvariantCulture),
                Airline = marketing,
                OperatingCarrier = Code(leg.OperatingAirline) is { Length: > 0 } operating ? operating : marketing,
                FlightNumber = CoreFaresSearchResultMapper.StripCarrierPrefix(leg.FlightNumber, marketing),
                Origin = resolveAirport(leg.Origin),
                Destination = resolveAirport(leg.Destination),
                DepartureTime = ParseDate(leg.DepartureDateTime)!.Value,
                ArrivalTime = ParseDate(leg.ArrivalDateTime)!.Value,
                Duration = duration,
                AccumulatedDuration = duration,
                BookingClass = leg.BookingClass?.Trim() ?? string.Empty,
                CabinClass = leg.CabinClass?.Trim() ?? string.Empty,
                DepTerminal = leg.DepartureTerminal?.Trim() ?? string.Empty,
                ArrTerminal = leg.ArrivalTerminal?.Trim() ?? string.Empty,
                Craft = leg.EquipmentType?.Trim() ?? string.Empty,
                AirlinePNR = leg.AirlinePnr?.Trim() ?? string.Empty,
                DefaultBaggage = CoreFaresSearchResultMapper.Trimmed(allowance?.BaggageInfo),
                BaggageWeight = CoreFaresSearchResultMapper.Trimmed(allowance?.BaggageInfo),
                CarryOnBaggage = CoreFaresSearchResultMapper.CabinBaggage(allowance),
                Stops = legCount - 1,
                StopOver = index < legCount - 1,
                ETicketEligible = true,
                Status = TicketedSegmentStatus,
                FlightStatus = FlightStatus.Confirmed
            };
        }

        /// <summary>CoreFares' passengers in its order, or null when there are none or one has no name or a pax type we don't know.</summary>
        internal static FlightPassenger[]? Passengers(List<CoreFaresImportPassenger>? theirs)
        {
            var list = theirs?.Where(p => p != null).ToList();
            if (list is not { Count: > 0 } || list.Any(p => string.IsNullOrWhiteSpace(p.LastName) || TypeOf(p.PaxType) == null))
            {
                return null;
            }

            return list.Select(Passenger).ToArray();
        }

        private static FlightPassenger Passenger(CoreFaresImportPassenger theirs)
        {
            var nationality = string.IsNullOrWhiteSpace(theirs.PassengerNationality)
                ? null
                : new Country { CountryCode = Code(theirs.PassengerNationality), Nationality = Code(theirs.PassengerNationality) };
            var passenger = new FlightPassenger
            {
                SupplierPaxId = theirs.PaxId,
                Title = theirs.Title?.Trim() ?? string.Empty,
                FirstName = theirs.FirstName?.Trim() ?? string.Empty,
                LastName = theirs.LastName!.Trim(),
                Type = TypeOf(theirs.PaxType)!.Value,
                Gender = Code(theirs.Gender) switch { Male => Gender.Male, Female => Gender.Female, _ => Gender.Null },
                Email = theirs.Email?.Trim() ?? string.Empty,
                CellPhone = theirs.Mobile?.Trim() ?? string.Empty,
                PassportNo = theirs.PassportNumber?.Trim() ?? string.Empty,
                // The import save stores Country as the nationality.
                Nationality = nationality,
                Country = nationality
            };
            if (ParseDate(theirs.Dob) is { } dob)
            {
                passenger.DateOfBirth = dob;
            }

            if (ParseDate(theirs.PassportDoe) is { } expiry)
            {
                passenger.PassportExpiry = expiry;
            }

            return passenger;
        }

        /// <summary>
        /// Each passenger's price from its pax type's row (base; tax + GST + its paid baggage), RAW supplier currency. False when
        /// a passenger has no fare or the passengers do not add up to <paramref name="totalFare"/> (absent = not proven: false).
        /// </summary>
        internal static bool Price(FlightPassenger[] passengers, List<CoreFaresImportPassenger> theirs, CoreFaresImportFare fare, string? agentCurrency, decimal? totalFare)
        {
            var booked = theirs.Where(p => p != null).ToList();
            for (int i = 0; i < passengers.Length; i++)
            {
                var (baseFare, tax) = FareOf(fare, passengers[i].Type);
                if (baseFare <= 0)
                {
                    return false;
                }

                decimal extras = booked[i].ExtraBaggage?.Where(e => e != null).Sum(e => e.Price ?? 0m) ?? 0m;
                passengers[i].Price = RawPrice(baseFare, tax + extras, fare.BranchCurrency!.Trim(), agentCurrency);
            }

            decimal sum = passengers.Sum(p => p.Price.SupplierPrice);
            return totalFare is decimal total && Math.Abs(sum - total) <= CoreFaresConstants.PriceTolerance;
        }

        private static (decimal BaseFare, decimal Tax) FareOf(CoreFaresImportFare fare, PassengerType type) => type switch
        {
            PassengerType.Child => (fare.SingleChdBaseFare ?? 0m, (fare.SingleChdTax ?? 0m) + (fare.SingleChdGst ?? 0m)),
            PassengerType.Infant => (fare.SingleInfBaseFare ?? 0m, (fare.SingleInfTax ?? 0m) + (fare.SingleInfGst ?? 0m)),
            _ => (fare.SingleAdtBaseFare ?? 0m, (fare.SingleAdtTax ?? 0m) + (fare.SingleAdtGst ?? 0m))
        };

        private static PriceAccounts RawPrice(decimal baseFare, decimal tax, string supplierCurrency, string? agentCurrency) => new()
        {
            AccPriceType = PriceType.PublishedFare,
            RateOfExchange = 1m,
            Currency = agentCurrency,
            CurrencyCode = agentCurrency,
            SupplierCurrency = supplierCurrency,
            PublishedFare = baseFare,
            Tax = tax,
            SupplierPrice = baseFare + tax,
            SupBaseFare = baseFare,
            SupBaseTax = tax,
            TaxBreakups = new List<TaxBreakup>()
        };

        private static PassengerType? TypeOf(string? paxType) => Code(paxType) switch
        {
            CoreFaresConstants.PaxTypeAdult => PassengerType.Adult,
            Child or ChildAlias => PassengerType.Child,
            Infant => PassengerType.Infant,
            _ => null
        };

        /// <summary>A CoreFares date as sent (no timezone conversion), or null when absent or not a date.</summary>
        internal static DateTime? ParseDate(string? value) =>
            DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

        private static TimeSpan ParseMinutes(string? minutes) =>
            int.TryParse(minutes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? TimeSpan.FromMinutes(value) : TimeSpan.Zero;

        private static string Code(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();
    }
}
