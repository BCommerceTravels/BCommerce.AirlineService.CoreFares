using System.Net;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared;
using BCommerce.Shared.Models;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>Import PNR = one CoreFares GetBooking (design doc §7k): only a fully ticketed booking is imported.</summary>
    public class ImportTests
    {
        private readonly FakeHttpHandler _handler = new();

        private const string Adult = "{\"bookingId\":70298,\"referenceNumber\":\"CFR122670298\",\"paxId\":11,\"title\":\"Mr\",\"firstName\":\"Arun\",\"lastName\":\"Kumar\"," +
            "\"dob\":\"1990-05-01T00:00:00\",\"gender\":\"M\",\"paxType\":\"ADT\",\"email\":\"a@example.com\",\"mobile\":\"500000000\",\"passportNumber\":\"P1234567\"," +
            "\"passengerNationality\":\"AE\",\"passportDOE\":\"2030-01-01T00:00:00\",\"passportIssuedCountry\":\"AE\",\"tickets\":[{\"ticketNumber\":\"2281234567890\"}]," +
            "\"extraBaggage\":[{\"price\":88.0,\"quantity\":5,\"baggageUnit\":\"KG\"},{\"price\":138.0,\"quantity\":5,\"baggageUnit\":\"KG\"}]}";

        private const string Child = "{\"bookingId\":70298,\"referenceNumber\":\"CFR122670298\",\"paxId\":12,\"title\":\"Mstr\",\"firstName\":\"Dev\",\"lastName\":\"Kumar\"," +
            "\"dob\":\"2018-03-01T00:00:00\",\"gender\":\"M\",\"paxType\":\"CHD\",\"tickets\":[{\"ticketNumber\":\"2281234567891\"}],\"extraBaggage\":[]}";

        private const string OutboundSegments = "{\"isReturn\":false,\"origin\":\"DEL\",\"destination\":\"STV\",\"departureDateTime\":\"2027-01-20T18:50:00\"," +
            "\"arrivalDateTime\":\"2027-01-20T20:50:00\",\"journeyDuration\":\"120\",\"flightNumber\":\"1294\",\"marketingAirline\":\"IX\",\"operatingAirline\":\"\"," +
            "\"bookingClass\":\"H\",\"cabinClass\":\"Economy\",\"airlinePnr\":\"S54678\"}," +
            "{\"isReturn\":false,\"origin\":\"STV\",\"destination\":\"BLR\",\"departureDateTime\":\"2027-01-20T23:15:00\",\"arrivalDateTime\":\"2027-01-21T01:15:00\"," +
            "\"journeyDuration\":\"120\",\"flightNumber\":\"IX1376\",\"marketingAirline\":\"IX\",\"bookingClass\":\"H\",\"cabinClass\":\"Economy\",\"airlinePnr\":\"S54678\"}";

        private const string ReturnSegment = "{\"isReturn\":true,\"origin\":\"BLR\",\"destination\":\"DEL\",\"departureDateTime\":\"2027-01-25T10:00:00\"," +
            "\"arrivalDateTime\":\"2027-01-25T12:45:00\",\"journeyDuration\":\"165\",\"flightNumber\":\"2001\",\"marketingAirline\":\"IX\",\"bookingClass\":\"H\"," +
            "\"cabinClass\":\"Economy\",\"airlinePnr\":\"S54678\"}";

        private const string Fares = "[{\"singleAdtBaseFare\":191.45,\"singleAdtTax\":80.01,\"singleAdtGST\":2.0,\"adtCount\":1,\"singleChdBaseFare\":150.0," +
            "\"singleChdTax\":50.0,\"singleChdGST\":0.0,\"chdCount\":1,\"singleInfBaseFare\":0.0,\"singleInfTax\":0,\"infCount\":0,\"branchCurrency\":\"AED\"}]";

        private const string Baggage = "[{\"paxType\":\"ADT\",\"cityPair\":\"DELSTV\",\"baggageInfo\":\"15 KGs, Max 1 pcs\",\"cabinBaggageInfo\":\"7 KGs, Max 1 pcs\"}," +
            "{\"paxType\":\"ADT\",\"cityPair\":\"STVBLR\",\"baggageInfo\":\"15 KGs, Max 1 pcs\",\"cabinBaggageInfo\":\"7 KGs, Max 1 pcs\"}]";

        // Adult 191.45 + 82.01 + paid bags 226.00; child 150.00 + 50.00.
        private const decimal BookingTotal = 699.46m;

        private static string Booking(string status = "Ticketed", string passengers = Adult + "," + Child, string segments = OutboundSegments,
            string fares = Fares, decimal? total = BookingTotal) =>
            "{\"statusCode\":200,\"message\":\"Success\",\"result\":{\"flightPassengerList\":[" + passengers + "],\"clientFlightDetails\":[{" +
            "\"status\":\"" + status + "\",\"pnr\":\"S54678\",\"isLCC\":true,\"validatingCarrier\":\"IX\"," +
            "\"totalFare\":" + (total?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null") + "," +
            "\"airFlightSegments\":[" + segments + "],\"airCalculatedFlightFares\":" + fares + ",\"airBaggageDetails\":" + Baggage + "}]}}";

        private Task<List<object>> Import(string body, string identifier = "70298")
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, body);
            return ConfiguredProvider.Over(_handler).RetrieveItineraryForImport(identifier);
        }

        private static string Refusal(List<object> answer) => Assert.IsType<InvalidOperationException>(Assert.Single(answer)).Message;

        [Fact]
        public async Task A_ticketed_booking_is_imported_with_its_references_flights_passengers_and_tickets()
        {
            var answer = await Import(Booking());

            Assert.Equal(4, answer.Count);
            var itinerary = Assert.IsType<FlightItinerary>(answer[0]);
            var tickets = Assert.IsType<Ticket[]>(answer[1]);
            Assert.Null(answer[2]);
            var rows = Assert.IsType<List<SegmentPTCDetail>>(answer[3]);

            Assert.Equal(("S54678", "70298", "CFR122670298", BookingSource.CoreFares), (itinerary.PNR, itinerary.SupplierLocatorCode, itinerary.TicketAdvisory, itinerary.FlightBookingSource));
            Assert.Equal(((int)BookingStatus.Ticketed, true, true, "IX"), (itinerary.BookingStatusId, itinerary.Ticketed, itinerary.IsLCC, itinerary.ValidatingAirlineCode));
            Assert.Equal(new[] { "2281234567890", "2281234567891" }, tickets.Select(t => t.TicketNumber));
            Assert.All(tickets, t => Assert.Equal("CFR122670298", t.TicketAdvisory));
            Assert.Equal(4, rows.Count); // two passengers x two flights
            var single = Assert.Single(_handler.Requests, r => r.Uri.Contains("/Air/GetBooking/", StringComparison.Ordinal));
            Assert.Equal("GET", single.Method);
            Assert.EndsWith("/Air/GetBooking/70298", single.Uri, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Flights_keep_CoreFares_details_and_the_booked_baggage()
        {
            var itinerary = (FlightItinerary)(await Import(Booking()))[0];

            Assert.Equal(2, itinerary.Segments.Length);
            var first = itinerary.Segments[0];
            Assert.Equal(("DEL", "STV", "IX", "1294", "H", "S54678"), (first.Origin.AirportCode, first.Destination.AirportCode, first.Airline, first.FlightNumber, first.BookingClass, first.AirlinePNR));
            Assert.Equal((new DateTime(2027, 1, 20, 18, 50, 0), TimeSpan.FromMinutes(120), 1, true), (first.DepartureTime, first.Duration, first.Stops, first.StopOver));
            Assert.Equal(("15 KGs, Max 1 pcs", "7 KGs, Max 1 pcs"), (first.DefaultBaggage, first.CarryOnBaggage));
            Assert.Equal("1376", itinerary.Segments[1].FlightNumber); // carrier prefix stripped
            Assert.Equal(("DEL", "BLR"), (itinerary.Origin, itinerary.Destination));
        }

        [Fact]
        public async Task Passengers_carry_their_details_and_raw_supplier_currency_prices_with_paid_bags_in_the_tax()
        {
            var itinerary = (FlightItinerary)(await Import(Booking()))[0];

            var adult = itinerary.Passenger[0];
            Assert.Equal(("Mr", "Arun", "Kumar", PassengerType.Adult, Gender.Male, 11L), (adult.Title, adult.FirstName, adult.LastName, adult.Type, adult.Gender, adult.SupplierPaxId));
            Assert.Equal((new DateTime(1990, 5, 1), "P1234567", new DateTime(2030, 1, 1), "AE"), (adult.DateOfBirth, adult.PassportNo, adult.PassportExpiry, adult.Country.CountryCode));
            Assert.Equal((191.45m, 308.01m, 499.46m, "AED", "BHD", 1m),
                (adult.Price.PublishedFare, adult.Price.Tax, adult.Price.SupplierPrice, adult.Price.SupplierCurrency, adult.Price.Currency, adult.Price.RateOfExchange));
            Assert.Equal((191.45m, 308.01m), (adult.Price.SupBaseFare, adult.Price.SupBaseTax));
            Assert.Equal("5 KG,5 KG", adult.BaggageCode);

            var child = itinerary.Passenger[1];
            Assert.Equal((PassengerType.Child, 150m, 50m), (child.Type, child.Price.PublishedFare, child.Price.Tax));
            Assert.Equal(BookingTotal, itinerary.Passenger.Sum(p => p.Price.SupplierPrice));
        }

        [Fact]
        public async Task A_return_flight_is_its_own_group()
        {
            var itinerary = (FlightItinerary)(await Import(Booking(segments: OutboundSegments + "," + ReturnSegment)))[0];

            Assert.Equal(new[] { 0, 0, 1 }, itinerary.Segments.Select(s => s.Group));
            Assert.Equal(new[] { 0, 1, 0 }, itinerary.Segments.Select(s => s.SegmentId));
            Assert.Equal(new[] { "1", "2", "3" }, itinerary.Segments.Select(s => s.FareInfoKey));
            Assert.Equal("BLR", itinerary.Destination); // the outbound destination, not the way home
        }

        [Fact]
        public async Task A_held_booking_is_refused()
        {
            Assert.Equal(CoreFaresImportMapper.NotTicketedMessage, Refusal(await Import(Booking("Booked"))));
        }

        [Theory]
        [InlineData("Cancelled")]
        [InlineData("Failed")]
        [InlineData("UnConfirmed")]
        public async Task A_booking_that_is_not_booked_is_refused_with_its_status(string status)
        {
            Assert.Equal($"CoreFares shows this booking as {status}, so it can't be imported.", Refusal(await Import(Booking(status))));
        }

        [Theory]
        [InlineData("TicketInProcess")]
        [InlineData("Pending")]
        [InlineData("Reserved")]
        public async Task A_booking_still_moving_is_refused_until_it_is_ticketed(string status)
        {
            Assert.StartsWith(CoreFaresImportMapper.StillMovingMessagePrefix, Refusal(await Import(Booking(status))));
        }

        [Fact]
        public async Task A_passenger_without_a_ticket_number_is_never_imported()
        {
            string noTicket = Child.Replace("[{\"ticketNumber\":\"2281234567891\"}]", "[]");

            Assert.Equal(CoreFaresImportMapper.TicketsMissingMessage, Refusal(await Import(Booking(passengers: Adult + "," + noTicket))));
        }

        [Theory]
        [InlineData(700.46)]
        [InlineData(null)]
        public async Task Fares_that_do_not_add_up_to_the_total_are_refused(double? total)
        {
            Assert.Equal(CoreFaresImportMapper.TotalMismatchMessage, Refusal(await Import(Booking(total: (decimal?)total))));
        }

        [Fact]
        public async Task A_total_within_a_cent_is_accepted()
        {
            Assert.IsType<FlightItinerary>((await Import(Booking(total: BookingTotal + 0.01m)))[0]);
        }

        [Fact]
        public async Task A_passenger_type_with_no_fare_is_refused()
        {
            string infant = Child.Replace("\"CHD\"", "\"INF\"");

            Assert.Equal(CoreFaresImportMapper.TotalMismatchMessage, Refusal(await Import(Booking(passengers: Adult + "," + infant))));
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("[{\"singleAdtBaseFare\":191.45,\"branchCurrency\":\"\"}]")]
        public async Task No_fare_or_no_currency_is_refused(string fares)
        {
            Assert.Equal(CoreFaresImportMapper.NoFareMessage, Refusal(await Import(Booking(fares: fares))));
        }

        [Fact]
        public async Task A_flight_without_times_is_refused()
        {
            string broken = OutboundSegments.Replace("\"departureDateTime\":\"2027-01-20T18:50:00\"", "\"departureDateTime\":\"soon\"");

            Assert.Equal(CoreFaresImportMapper.NoFlightsMessage, Refusal(await Import(Booking(segments: broken))));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{\"bookingId\":70298,\"paxId\":11,\"firstName\":\"Arun\",\"lastName\":\"Kumar\",\"paxType\":\"SRC\",\"tickets\":[{\"ticketNumber\":\"1\"}]}")]
        public async Task No_passengers_or_an_unknown_pax_type_is_refused(string passengers)
        {
            Assert.Equal(CoreFaresImportMapper.NoPassengersMessage, Refusal(await Import(Booking(passengers: passengers))));
        }

        [Theory]
        [InlineData("S54678")]
        [InlineData("CFR122670298")]
        [InlineData("")]
        [InlineData("0")]
        [InlineData("-5")]
        public async Task Anything_but_a_CoreFares_booking_id_is_refused_without_a_call(string identifier)
        {
            var answer = await ConfiguredProvider.Over(_handler).RetrieveItineraryForImport(identifier);

            Assert.Equal(CoreFaresProvider.ImportNeedsBookingIdMessage, Refusal(answer));
            Assert.Empty(_handler.Requests);
        }

        [Theory]
        [InlineData(HttpStatusCode.NotFound, "{\"statusCode\":404,\"message\":\"Booking not found\"}")]
        [InlineData(HttpStatusCode.InternalServerError, "{}")]
        [InlineData(HttpStatusCode.OK, "not json")]
        [InlineData(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":null}")]
        public async Task An_unanswered_or_unreadable_booking_is_refused(HttpStatusCode status, string body)
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(status, body);

            var answer = await ConfiguredProvider.Over(_handler).RetrieveItineraryForImport("70298");

            Assert.Equal(CoreFaresProvider.ImportNotReadMessage, Refusal(answer));
        }

        [Fact]
        public async Task A_failed_sign_in_is_refused_without_reading_the_booking()
        {
            _handler.Enqueue(HttpStatusCode.Unauthorized, "{}");

            var answer = await ConfiguredProvider.Over(_handler).RetrieveItineraryForImport("70298");

            Assert.Equal(CoreFaresProvider.ImportNotSignedInMessage, Refusal(answer));
            Assert.DoesNotContain(_handler.Requests, r => r.Uri.Contains("/Air/GetBooking/", StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_provider_without_supplier_settings_is_refused_without_a_call()
        {
            var provider = ConfiguredProvider.Over(_handler);
            provider.providerSessionData.SuppEndPoints = new Dictionary<string, string>();

            Assert.Equal(CoreFaresProvider.ImportNotConfiguredMessage, Refusal(await provider.RetrieveItineraryForImport("70298")));
            Assert.Empty(_handler.Requests);
        }
    }
}
