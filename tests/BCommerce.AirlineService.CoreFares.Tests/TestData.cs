using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>Requests and supplier options shaped like the CoreFares documentation samples.</summary>
    internal static class TestData
    {
        internal static readonly DateTime Outbound = new(2026, 4, 15);
        internal static readonly DateTime Inbound = new(2026, 4, 20);

        internal static SearchRequest OneWay(string origin = "DEL", string destination = "BLR", int adults = 1, int children = 0, int infants = 0) =>
            new()
            {
                Type = SearchType.OneWay,
                AdultCount = adults,
                ChildCount = children,
                InfantCount = infants,
                Segments = new[] { Segment(origin, destination, Outbound) }
            };

        internal static SearchRequest Return(string origin = "DEL", string destination = "BLR") =>
            new()
            {
                Type = SearchType.Return,
                AdultCount = 1,
                Segments = new[] { Segment(origin, destination, Outbound), Segment(destination, origin, Inbound) }
            };

        internal static SearchRequest MultiCity(params (string Origin, string Destination)[] legs) =>
            new()
            {
                Type = SearchType.MultiWay,
                AdultCount = 1,
                Segments = legs.Select((leg, i) => Segment(leg.Origin, leg.Destination, Outbound.AddDays(i * 5))).ToArray()
            };

        internal static FlightSegment Segment(string origin, string destination, DateTime date, CabinClass cabin = CabinClass.Economy) =>
            new() { Origin = origin, Destination = destination, PreferredDepartureTime = date, flightCabinClass = cabin };

        internal static CoreFaresSegment Seg(string origin, string destination, string flight = "6E2487", string carrier = "6E", bool isReturn = false) =>
            new()
            {
                Origin = origin,
                Destination = destination,
                FlightNumber = flight,
                MarketingAirline = carrier,
                OperatingAirline = carrier,
                IsReturn = isReturn,
                DepartureDateTime = Outbound.AddHours(19),
                ArrivalDateTime = Outbound.AddHours(21).AddMinutes(55),
                JourneyDuration = "175",
                BookingClass = "R",
                CabinClass = "Y",
                EquipmentType = "321"
            };

        /// <summary>The documented DEL-BLR sample: 2566.86 base + 465.77 tax + 18.00 GST = 3050.63.</summary>
        internal static CoreFaresFlightOption DelBlrOption(params CoreFaresSegment[] segments) => new()
        {
            SearchIdentifier = "cb4ae8ad-a2e1-4f62-80f5-cd7f951023a4",
            FlightOptionId = 3536,
            ValidatingCarrier = "6E",
            IsLcc = true,
            TotalFare = 3050.63m,
            Segments = segments.Length > 0 ? segments.ToList() : new List<CoreFaresSegment> { Seg("DEL", "BLR") },
            Fares = new List<CoreFaresCalculatedFare>
            {
                new() { SingleAdtBaseFare = 2566.86m, SingleAdtTax = 465.77m, SingleAdtGst = 18.00m, AdtCount = 1, BranchCurrency = "INR" }
            },
            Baggage = new List<CoreFaresBaggage>
            {
                new() { PaxType = "ADT", CityPair = "DELBLR", BaggageInfo = "15 KGs", CabinBaggageInfo = "7 KGs" }
            }
        };

        internal static Airport Airport(string? code) => new() { AirportCode = code, CityCode = code, CountryCode = "IN" };
    }
}
