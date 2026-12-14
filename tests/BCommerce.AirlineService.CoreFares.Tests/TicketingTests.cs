using System.Net;
using System.Text.Json;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared;
using BCommerce.Shared.Infra.Handler;
using BCommerce.Shared.Models;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>Ticketing = CoreFares TicketOrder (design doc §7g).</summary>
    public class TicketingTests
    {
        private const long BookingId = 48560;
        private const string GetBookingPath = "/Air/GetBooking/48560";
        private const string TicketOrderPath = "/Air/TicketOrder";

        private readonly FakeHttpHandler _handler = new();
        private int _waits;

        /// <summary>One CoreFares passenger in a booking answer.</summary>
        private sealed record Pax(string First, string Last, string Type = "ADT", long PaxId = 201088, string? Ticket = null, string? Passport = null);

        private static readonly Pax Arun = new("Arun", "Kumar", Ticket: "0982400000001");
        private static readonly Pax Meena = new("Meena", "Kumar", PaxId: 201089, Ticket: "0982400000002");

        private static FlightPassenger Ours(string first, string last, PassengerType type = PassengerType.Adult, int paxId = 1, string? passport = "Z1234567") => new()
        {
            PaxId = paxId,
            FirstName = first,
            LastName = last,
            Type = type,
            PassportNo = passport!,
            DocType = "P",
            PassportExpiry = passport == null ? default : new DateTime(2031, 1, 15),
            DateOfIssuence = passport == null ? default : new DateTime(2021, 1, 16),
            Country = new Country { CountryCode = "IN" }
        };

        private static FlightItinerary Itinerary(params FlightPassenger[] passengers) => new()
        {
            PNR = "CTO93T",
            SupplierLocatorCode = BookingId.ToString(),
            FlightId = 77,
            ValidatingAirlineCode = "AI",
            Passenger = passengers.Length == 0 ? new[] { Ours("Arun", "Kumar") } : passengers
        };

        private static string Booking(string status, bool isLcc = false, bool priceChange = false, bool passportAtTicketing = false, params Pax[] pax)
        {
            var passengers = (pax.Length == 0 ? new[] { Arun } : pax).Select(p =>
                "{\"bookingId\":" + BookingId + ",\"referenceNumber\":\"CFR022652783\",\"paxId\":" + p.PaxId + ",\"firstName\":\"" + p.First + "\",\"lastName\":\"" + p.Last +
                "\",\"paxType\":\"" + p.Type + "\",\"passportNumber\":" + (p.Passport == null ? "null" : "\"" + p.Passport + "\"") +
                ",\"tickets\":[" + (p.Ticket == null ? "" : "{\"ticketNumber\":\"" + p.Ticket + "\"}") + "]}");
            return "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[" + string.Join(",", passengers) + "]," +
                "\"clientflightDetails\":[{\"status\":\"" + status + "\",\"pnr\":\"CTO93T\",\"totalFare\":3120.40,\"isLCC\":" + Bool(isLcc) +
                ",\"isPriceChange\":" + Bool(priceChange) + ",\"passportRequiredAtTicketing\":" + Bool(passportAtTicketing) + "}]}}";
        }

        private static string Bool(bool value) => value ? "true" : "false";

        private FakeHttpHandler LoggedIn() => _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk);

        private Task<ApiResponseHandler> Ticket(FlightItinerary? itinerary = null) =>
            ConfiguredProvider.Over(_handler, _ => { _waits++; return Task.CompletedTask; })
                .Ticket(itinerary ?? Itinerary(), new Dictionary<string, string>(), string.Empty);

        private static TicketingResponse Answer(ApiResponseHandler answer) =>
            Assert.IsType<TicketingResponse>(Assert.IsType<ApiOkResponse>(answer).Result);

        private static string ErrorOf(ApiResponseHandler answer) => Assert.IsType<ApiErrorResponse>(answer).Error;

        private int Calls(string path) => _handler.Requests.Count(r => r.Uri.EndsWith(path, StringComparison.Ordinal));

        // ---- the normal path ----

        [Fact]
        public async Task Booked_hold_is_ordered_once_then_followed_to_Ticketed()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked"))
                .Enqueue(HttpStatusCode.OK, Booking("TicketInProcess"))
                .Enqueue(HttpStatusCode.OK, Booking("Ticketed"));

            var answer = Answer(await Ticket());

            Assert.Equal((TicketingResponseStatus.Successful, "CTO93T"), (answer.Status, answer.PNR));
            var ticket = Assert.Single(answer.Tickets);
            Assert.Equal(("0982400000001", 1, 77, "Arun", "AI", "CFR022652783"),
                (ticket.TicketNumber, ticket.PaxId, ticket.FlightId, ticket.PaxFirstName, ticket.ValidatingAriline, ticket.TicketAdvisory));
            var order = Assert.Single(_handler.Requests, r => r.Uri.EndsWith(TicketOrderPath, StringComparison.Ordinal));
            Assert.Equal(("POST", "Bearer jwt-1"), (order.Method, order.Authorization));
            using var body = JsonDocument.Parse(order.Body!);
            Assert.Equal(BookingId, body.RootElement.GetProperty("bookingId").GetInt64());
            Assert.False(body.RootElement.TryGetProperty("passengerPassportDetails", out _));
            Assert.False(body.RootElement.TryGetProperty("priceChangeAcceptance", out _)); // a new fare is never accepted automatically
            Assert.Equal(1, _waits);
        }

        [Fact]
        public async Task Ticket_order_answered_Ticketed_needs_no_polling()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked")).Enqueue(HttpStatusCode.OK, Booking("Ticketed"));

            Assert.Equal(TicketingResponseStatus.Successful, Answer(await Ticket()).Status);
            Assert.Equal((1, 0), (Calls(GetBookingPath), _waits));
        }

        [Fact]
        public async Task Already_ticketed_booking_is_answered_without_resending_the_order()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Ticketed"));

            Assert.Equal(TicketingResponseStatus.Successful, Answer(await Ticket()).Status);
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Fact]
        public async Task Ticketing_already_in_process_is_followed_without_resending_the_order()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("TicketInProcess")).Enqueue(HttpStatusCode.OK, Booking("Ticketed"));

            Assert.Equal(TicketingResponseStatus.Successful, Answer(await Ticket()).Status);
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        // ---- refused before TicketOrder (nothing sent: the API refunds) ----

        [Fact]
        public async Task Lcc_booking_is_refused_without_an_order()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked", isLcc: true));

            Assert.Equal(CoreFaresTicketingService.LccMessage, ErrorOf(await Ticket()));
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Fact]
        public async Task A_changed_fare_is_never_accepted_automatically()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked", priceChange: true));

            var error = ErrorOf(await Ticket());

            Assert.Contains("3120.40", error);
            Assert.Contains("Nothing was ticketed", error);
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Theory]
        [InlineData("Cancelled")]
        [InlineData("Failed")]
        [InlineData("UnConfirmed")]
        public async Task Booking_that_is_not_a_hold_is_refused_naming_its_status(string status)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking(status));

            Assert.Contains($"'{status}'", ErrorOf(await Ticket()));
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Theory]
        [InlineData(HttpStatusCode.InternalServerError, "{}")]
        [InlineData(HttpStatusCode.OK, "not json")]
        public async Task Unreadable_booking_fails_closed_without_an_order(HttpStatusCode status, string body)
        {
            LoggedIn().Enqueue(status, body);

            Assert.Equal(CoreFaresTicketingService.NotReadMessage, ErrorOf(await Ticket()));
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("CFR022652783")]
        [InlineData("0")]
        public async Task Missing_or_invalid_booking_id_is_refused_without_any_call(string? stored)
        {
            var itinerary = Itinerary();
            itinerary.SupplierLocatorCode = stored!;

            Assert.Equal(CoreFaresProvider.TicketMissingBookingIdMessage, ErrorOf(await Ticket(itinerary)));
            Assert.Empty(_handler.Requests);
        }

        // ---- passports at ticketing ----

        [Fact]
        public async Task Passports_CoreFares_still_needs_are_sent_by_its_pax_id_and_given_ones_are_not_resent()
        {
            var given = Meena with { Passport = "Y7654321" };
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked", passportAtTicketing: true, pax: new[] { Arun, given }))
                .Enqueue(HttpStatusCode.OK, Booking("Ticketed", pax: new[] { Arun, Meena }));

            var answer = Answer(await Ticket(Itinerary(Ours("ARUN", "kumar"), Ours("Meena", "Kumar", paxId: 2))));

            Assert.Equal(2, answer.Tickets.Length);
            using var body = JsonDocument.Parse(Assert.Single(_handler.Requests, r => r.Uri.EndsWith(TicketOrderPath, StringComparison.Ordinal)).Body!);
            var passport = Assert.Single(body.RootElement.GetProperty("passengerPassportDetails").EnumerateArray());
            Assert.Equal((201088L, "Z1234567", "2031-01-15", "2021-01-16", "IN"),
                (passport.GetProperty("paxId").GetInt64(), passport.GetProperty("passportNumber").GetString(), passport.GetProperty("passportDOE").GetString(),
                 passport.GetProperty("passportDOI").GetString(), passport.GetProperty("passportIssuedCountry").GetString()));
        }

        [Fact]
        public async Task A_passport_CoreFares_needs_but_we_lack_is_refused_without_an_order()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked", passportAtTicketing: true));

            var error = ErrorOf(await Ticket(Itinerary(Ours("Arun", "Kumar", passport: null))));

            Assert.Contains("Passenger 1: passport number is required.", error);
            Assert.DoesNotContain("Arun", error); // no passenger data in the text
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        // ---- TicketOrder answers ----

        [Fact]
        public async Task Ticket_order_refused_by_CoreFares_shows_its_reason()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked"))
                .Enqueue(HttpStatusCode.Conflict, "{\"message\":\"PRICE_CHANGE_NOT_ACCEPTED: Fare has changed for this booking.\"}");

            var error = ErrorOf(await Ticket());

            Assert.Contains("PRICE_CHANGE_NOT_ACCEPTED", error);
            Assert.Equal(1, Calls(GetBookingPath));
        }

        [Fact]
        public async Task Lost_ticket_order_is_never_resent_and_get_booking_decides()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked"))
                .EnqueueFailure(new TaskCanceledException("deadline"))
                .Enqueue(HttpStatusCode.OK, Booking("Ticketed"));

            Assert.Equal(TicketingResponseStatus.Successful, Answer(await Ticket()).Status);
            Assert.Equal(1, Calls(TicketOrderPath));
        }

        [Fact]
        public async Task Ticketing_not_finished_after_polling_is_in_progress_without_tickets()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked")).Enqueue(HttpStatusCode.InternalServerError, "{}");
            for (int poll = 0; poll < 6; poll++)
            {
                _handler.Enqueue(HttpStatusCode.OK, Booking("TicketInProcess"));
            }

            var answer = Answer(await Ticket());

            Assert.Equal((TicketingResponseStatus.InProgress, CoreFaresTicketingService.InProgressMessage), (answer.Status, answer.Message));
            Assert.Null(answer.Tickets);
            Assert.Equal((1, 6), (Calls(TicketOrderPath), _waits));
        }

        [Fact]
        public async Task Failed_after_the_order_is_refused()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked")).Enqueue(HttpStatusCode.OK, Booking("Failed"));

            Assert.Contains("status Failed", ErrorOf(await Ticket()));
        }

        // ---- ticket numbers onto our passengers ----

        [Fact]
        public async Task A_passenger_without_a_ticket_number_is_never_saved_and_answers_in_progress()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Ticketed", pax: new[] { Arun, Meena with { Ticket = null } }));

            var answer = Answer(await Ticket(Itinerary(Ours("Arun", "Kumar"), Ours("Meena", "Kumar", paxId: 2))));

            Assert.Equal(TicketingResponseStatus.InProgress, answer.Status);
            Assert.Null(answer.Tickets);
        }

        [Fact]
        public async Task Names_match_by_letters_and_pax_type_whatever_the_order()
        {
            var child = new Pax("Ria", "Kumar", "CHD", 201090, "0982400000003");
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Ticketed", pax: new[] { child, Meena, Arun }));

            var tickets = Answer(await Ticket(Itinerary(Ours(" arun ", "KUMAR"), Ours("Meena", "Kumar", paxId: 2), Ours("Ria", "Kumar", PassengerType.Child, 3)))).Tickets;

            Assert.Equal(new[] { "0982400000001", "0982400000002", "0982400000003" }, tickets.Select(t => t.TicketNumber));
        }

        [Fact]
        public async Task An_unmatched_name_takes_the_same_position_when_the_counts_agree()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Ticketed", pax: new Pax("ARUNKUMAR", "MR", Ticket: "0982400000009")));

            Assert.Equal("0982400000009", Assert.Single(Answer(await Ticket()).Tickets).TicketNumber);
        }

        [Fact]
        public async Task Failed_login_sends_nothing()
        {
            _handler.Enqueue(HttpStatusCode.Unauthorized, "{}");

            Assert.Equal(CoreFaresTicketingService.NotReadMessage, ErrorOf(await Ticket()));
            Assert.Equal(0, Calls(TicketOrderPath));
        }
    }
}
