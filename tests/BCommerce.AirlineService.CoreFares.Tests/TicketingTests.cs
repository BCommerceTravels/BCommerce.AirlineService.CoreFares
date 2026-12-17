using System.Net;
using System.Text.Json;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared;
using BCommerce.Shared.Infra.Handler;
using BCommerce.Shared.Models;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>Ticketing = CoreFares TicketOrder, one GetBooking after it (design doc §7g, §7h).</summary>
    public class TicketingTests
    {
        private const long BookingId = 48560;
        private const string GetBookingPath = "/Air/GetBooking/48560";
        private const string TicketOrderPath = "/Air/TicketOrder";

        private readonly FakeHttpHandler _handler = new();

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

        private static string Booking(string status, bool isLcc = false, bool priceChange = false, params Pax[] pax)
        {
            var passengers = (pax.Length == 0 ? new[] { Arun } : pax).Select(p =>
                "{\"bookingId\":" + BookingId + ",\"referenceNumber\":\"CFR022652783\",\"paxId\":" + p.PaxId + ",\"firstName\":\"" + p.First + "\",\"lastName\":\"" + p.Last +
                "\",\"paxType\":\"" + p.Type + "\",\"passportNumber\":" + (p.Passport == null ? "null" : "\"" + p.Passport + "\"") +
                ",\"tickets\":[" + (p.Ticket == null ? "" : "{\"ticketNumber\":\"" + p.Ticket + "\"}") + "]}");
            return "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[" + string.Join(",", passengers) + "]," +
                "\"clientflightDetails\":[{\"status\":\"" + status + "\",\"pnr\":\"CTO93T\",\"totalFare\":3120.40,\"isLCC\":" + Bool(isLcc) +
                ",\"isPriceChange\":" + Bool(priceChange) + "}]}}";
        }

        private static string Bool(bool value) => value ? "true" : "false";

        private FakeHttpHandler LoggedIn() => _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk);

        private FakeTicketOrderMarks _marks = new();

        private Task<ApiResponseHandler> Ticket(FlightItinerary? itinerary = null) =>
            ConfiguredProvider.Over(_handler, ticketOrderMarks: _marks)
                .Ticket(itinerary ?? Itinerary(), new Dictionary<string, string>(), string.Empty);

        private static TicketingResponse Answer(ApiResponseHandler answer) =>
            Assert.IsType<TicketingResponse>(Assert.IsType<ApiOkResponse>(answer).Result);

        private static string ErrorOf(ApiResponseHandler answer) => Assert.IsType<ApiErrorResponse>(answer).Error;

        private int Calls(string path) => _handler.Requests.Count(r => r.Uri.EndsWith(path, StringComparison.Ordinal));

        // ---- the normal path ----

        [Fact]
        public async Task Booked_hold_is_ordered_once_then_read_once_to_Ticketed()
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
            var passport = Assert.Single(body.RootElement.GetProperty("passengerPassportDetails").EnumerateArray()); // always sent
            Assert.Equal((201088L, "Z1234567"), (passport.GetProperty("paxId").GetInt64(), passport.GetProperty("passportNumber").GetString()));
            Assert.False(body.RootElement.TryGetProperty("priceChangeAcceptance", out _)); // a new fare is never accepted automatically
            Assert.Equal(2, Calls(GetBookingPath)); // the check before ordering + the one read after it
        }

        [Fact]
        public async Task An_unanswered_read_after_the_order_keeps_the_orders_own_answer()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked")).Enqueue(HttpStatusCode.OK, Booking("Ticketed"));

            Assert.Equal(TicketingResponseStatus.Successful, Answer(await Ticket()).Status);
            Assert.Equal(2, Calls(GetBookingPath));
        }

        [Fact]
        public async Task Already_ticketed_booking_is_answered_without_resending_the_order()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Ticketed"));

            Assert.Equal(TicketingResponseStatus.Successful, Answer(await Ticket()).Status);
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Fact]
        public async Task Ticketing_already_in_process_is_in_progress_without_resending_the_order_or_reading_again()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("TicketInProcess"));

            var answer = Answer(await Ticket());

            Assert.Equal((TicketingResponseStatus.InProgress, CoreFaresTicketingService.InProgressMessage), (answer.Status, answer.Message));
            Assert.Equal((0, 1), (Calls(TicketOrderPath), Calls(GetBookingPath)));
        }

        // ---- refused before TicketOrder (nothing sent: the API refunds) ----

        // ---- LCC: CoreFares tickets it at booking; never a TicketOrder (design doc §7i) ----

        private static FlightItinerary LccItinerary()
        {
            var itinerary = Itinerary();
            itinerary.IsLCC = true;
            return itinerary;
        }

        [Fact]
        public async Task An_LCC_booking_shown_Booked_is_waited_for_and_never_ordered()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked", isLcc: true));

            Assert.Equal(TicketingResponseStatus.InProgress, Answer(await Ticket(LccItinerary())).Status);
            Assert.Equal(0, Calls(TicketOrderPath));
            Assert.Empty(_marks.Marked);
        }

        [Fact]
        public async Task An_LCC_booking_ticketed_by_CoreFares_takes_the_airline_pnr_as_ticket_number()
        {
            // The live 6E sample (2026-12-15): ticketNumber = airline PNR, list spelled clientFlightDetails.
            LoggedIn().Enqueue(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[{\"bookingId\":" + BookingId +
                ",\"referenceNumber\":\"CFR122669933\",\"paxId\":252906,\"firstName\":\"ARUN\",\"lastName\":\"KUMAR\",\"paxType\":\"ADT\"," +
                "\"tickets\":[{\"ticketNumber\":\"YWFBH19\"}],\"extraBaggage\":[],\"seats\":[]}]," +
                "\"clientFlightDetails\":[{\"validatingCarrier\":\"6E\",\"totalFare\":336.26,\"airFlightSegments\":[{\"airlinePnr\":\"YWFBH19\"}]," +
                "\"status\":\"Ticketed\",\"pnr\":\"YWFBH19\",\"isLCC\":true,\"isPriceChange\":false}],\"errorMessage\":null}}");

            var answer = Answer(await Ticket(LccItinerary()));

            Assert.Equal((TicketingResponseStatus.Successful, "YWFBH19"), (answer.Status, answer.PNR));
            Assert.Equal("YWFBH19", Assert.Single(answer.Tickets).TicketNumber);
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Fact]
        public async Task An_unreadable_LCC_booking_is_in_progress_never_refused()
        {
            // Book may already have ticketed it: refusing would release money for an issued ticket.
            LoggedIn().Enqueue(HttpStatusCode.InternalServerError, "{}");

            Assert.Equal(TicketingResponseStatus.InProgress, Answer(await Ticket(LccItinerary())).Status);
        }

        [Fact]
        public async Task An_LCC_booking_CoreFares_did_not_confirm_is_refused_with_the_not_booked_prefix()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Failed", isLcc: true));

            Assert.StartsWith(CoreFaresProvider.NotBookedTicketPrefix, ErrorOf(await Ticket(LccItinerary())));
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
        [InlineData("Cancelled", CoreFaresProvider.CancelledTicketPrefix)]
        [InlineData("Failed", CoreFaresProvider.NotBookedTicketPrefix)]
        [InlineData("UnConfirmed", CoreFaresProvider.NotBookedTicketPrefix)]
        public async Task Booking_that_is_not_booked_is_refused_with_its_prefix_and_status(string status, string prefix)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking(status));

            var error = ErrorOf(await Ticket());

            Assert.StartsWith(prefix, error);
            Assert.Contains($"status {status}", error);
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

        private JsonElement[] SentPassports()
        {
            using var body = JsonDocument.Parse(Assert.Single(_handler.Requests, r => r.Uri.EndsWith(TicketOrderPath, StringComparison.Ordinal)).Body!);
            return body.RootElement.GetProperty("passengerPassportDetails").EnumerateArray().Select(p => p.Clone()).ToArray();
        }

        [Fact]
        public async Task Every_passengers_passport_is_sent_by_its_pax_id_even_when_given_at_Book_and_not_required()
        {
            var given = Meena with { Passport = "Y7654321" };
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked", pax: new[] { Arun, given }))
                .Enqueue(HttpStatusCode.OK, Booking("Ticketed", pax: new[] { Arun, Meena }));

            var answer = Answer(await Ticket(Itinerary(Ours("ARUN", "kumar"), Ours("Meena", "Kumar", paxId: 2, passport: "Y7654321"))));

            Assert.Equal(2, answer.Tickets.Length);
            var passports = SentPassports();
            Assert.Equal(2, passports.Length);
            Assert.Equal((201088L, "Z1234567", "2031-01-15", "2021-01-16", "IN"),
                (passports[0].GetProperty("paxId").GetInt64(), passports[0].GetProperty("passportNumber").GetString(), passports[0].GetProperty("passportDOE").GetString(),
                 passports[0].GetProperty("passportDOI").GetString(), passports[0].GetProperty("passportIssuedCountry").GetString()));
            Assert.Equal((201089L, "Y7654321"), (passports[1].GetProperty("paxId").GetInt64(), passports[1].GetProperty("passportNumber").GetString()));
        }

        [Fact]
        public async Task Same_name_passengers_each_send_their_own_passport()
        {
            var twin = Arun with { PaxId = 201090, Ticket = "0982400000003" };
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked", pax: new[] { Arun, twin }))
                .Enqueue(HttpStatusCode.OK, Booking("Ticketed", pax: new[] { Arun, twin }));

            await Ticket(Itinerary(Ours("Arun", "Kumar"), Ours("Arun", "Kumar", paxId: 2, passport: "Z7654321")));

            Assert.Equal(new[] { (201088L, "Z1234567"), (201090L, "Z7654321") },
                SentPassports().Select(p => (p.GetProperty("paxId").GetInt64(), p.GetProperty("passportNumber").GetString())).ToArray());
        }

        [Fact]
        public async Task A_missing_passport_is_refused_without_an_order_even_when_CoreFares_does_not_ask_for_one()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked"));

            var error = ErrorOf(await Ticket(Itinerary(Ours("Arun", "Kumar", passport: null))));

            Assert.Contains("Passenger 1: passport number is required.", error);
            Assert.DoesNotContain("Arun", error); // no passenger data in the text
            Assert.False(CoreFaresProvider.IsRetryableTicketRefusal(error)); // the agent must fix the passenger first
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Fact]
        public async Task A_national_id_instead_of_a_passport_is_refused_without_an_order()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked"));
            var traveller = Ours("Arun", "Kumar");
            traveller.DocType = "I";

            var error = ErrorOf(await Ticket(Itinerary(traveller)));

            Assert.Contains("an identity card is not accepted", error);
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Fact]
        public async Task A_CoreFares_passenger_we_cannot_match_is_refused_without_an_order()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked", pax: new[] { Arun, Meena }));

            var error = ErrorOf(await Ticket(Itinerary(Ours("Arun", "Kumar"))));

            Assert.StartsWith(CoreFaresTicketingService.UnmatchedPassengerForPassportMessage, error);
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Fact]
        public async Task A_booking_CoreFares_lists_without_passengers_is_refused_without_an_order()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[]," +
                "\"clientflightDetails\":[{\"status\":\"Booked\",\"pnr\":\"CTO93T\",\"totalFare\":3120.40,\"isLCC\":false,\"isPriceChange\":false}]}}");

            var error = ErrorOf(await Ticket());

            Assert.StartsWith(CoreFaresTicketingService.NoPassengersForPassportsMessage, error);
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
        public async Task Ticketing_still_in_process_at_the_one_read_after_the_order_is_in_progress_without_tickets()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked")).Enqueue(HttpStatusCode.InternalServerError, "{}")
                .Enqueue(HttpStatusCode.OK, Booking("TicketInProcess"));

            var answer = Answer(await Ticket());

            Assert.Equal((TicketingResponseStatus.InProgress, CoreFaresTicketingService.InProgressMessage), (answer.Status, answer.Message));
            Assert.Null(answer.Tickets);
            Assert.Equal((1, 2), (Calls(TicketOrderPath), Calls(GetBookingPath)));
        }

        [Fact]
        public async Task Failed_at_the_read_after_the_order_is_refused_with_the_not_booked_prefix()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked")).Enqueue(HttpStatusCode.OK, Booking("TicketInProcess"))
                .Enqueue(HttpStatusCode.OK, Booking("Failed"));

            var error = ErrorOf(await Ticket());

            Assert.StartsWith(CoreFaresProvider.NotBookedTicketPrefix, error);
            Assert.Contains("status Failed", error);
        }

        // ---- the follow-up job's calls (design doc §7h) ----

        [Theory]
        [InlineData("Pending")]
        [InlineData("BookingInProcess")]
        public async Task A_booking_still_being_booked_is_in_progress_without_an_order_or_more_reads(string status)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking(status));

            Assert.Equal(TicketingResponseStatus.InProgress, Answer(await Ticket()).Status);
            Assert.Equal((0, 1), (Calls(TicketOrderPath), Calls(GetBookingPath)));
            Assert.Empty(_marks.Marked);
        }

        [Fact]
        public async Task A_Booked_booking_whose_order_was_already_sent_is_in_progress_never_ordered_again()
        {
            _marks.Marked.Add(BookingId);
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked"));

            Assert.Equal(TicketingResponseStatus.InProgress, Answer(await Ticket()).Status);
            Assert.Equal((0, 1), (Calls(TicketOrderPath), Calls(GetBookingPath)));
        }

        [Fact]
        public async Task An_unreadable_mark_never_sends_the_order()
        {
            _marks = new FakeTicketOrderMarks { FailReads = true };
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked"));

            Assert.Equal(TicketingResponseStatus.InProgress, Answer(await Ticket()).Status);
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Fact]
        public async Task A_mark_that_cannot_be_written_refuses_without_an_order()
        {
            _marks = new FakeTicketOrderMarks { FailWrites = true };
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked"));

            Assert.Equal(CoreFaresTicketingService.NotMarkedMessage, ErrorOf(await Ticket()));
            Assert.Equal(0, Calls(TicketOrderPath));
        }

        [Fact]
        public async Task Conjunction_tickets_keep_every_number_the_first_as_ticket_the_rest_as_conjunction()
        {
            // A long multi-city journey can be issued on more than one ticket per passenger.
            LoggedIn().Enqueue(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[{\"bookingId\":" + BookingId +
                ",\"referenceNumber\":\"CFR022652783\",\"paxId\":201088,\"firstName\":\"Arun\",\"lastName\":\"Kumar\",\"paxType\":\"ADT\"," +
                "\"tickets\":[{\"ticketNumber\":\"0982400000001\"},{\"ticketNumber\":\"0982400000002\"},{\"ticketNumber\":\"0982400000002\"}]}]," +
                "\"clientflightDetails\":[{\"status\":\"Ticketed\",\"pnr\":\"CTO93T\",\"totalFare\":3120.40,\"isLCC\":false,\"isPriceChange\":false}]}}");

            var ticket = Assert.Single(Answer(await Ticket()).Tickets);

            Assert.Equal(("0982400000001", "0982400000002"), (ticket.TicketNumber, ticket.ConjunctionNumber));
        }

        [Fact]
        public async Task A_single_ticket_has_an_empty_conjunction_number()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Ticketed"));

            Assert.Equal(string.Empty, Assert.Single(Answer(await Ticket()).Tickets).ConjunctionNumber);
        }

        [Fact]
        public async Task A_refused_order_removes_the_mark_so_the_booking_can_be_ticketed_again()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked")).Enqueue(HttpStatusCode.BadRequest, "{\"message\":\"Insufficient balance\"}");

            ErrorOf(await Ticket());

            Assert.Empty(_marks.Marked);
        }

        [Fact]
        public async Task A_lost_order_keeps_the_mark()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Booked")).EnqueueFailure(new TaskCanceledException("deadline"))
                .Enqueue(HttpStatusCode.OK, Booking("Booked"));

            Assert.Equal(TicketingResponseStatus.InProgress, Answer(await Ticket()).Status);
            Assert.Contains(BookingId, _marks.Marked);
        }

        [Fact]
        public async Task An_unreadable_booking_after_an_order_is_in_progress_not_refused()
        {
            _marks.Marked.Add(BookingId);
            LoggedIn().Enqueue(HttpStatusCode.InternalServerError, "{}");

            Assert.Equal(TicketingResponseStatus.InProgress, Answer(await Ticket()).Status);
        }

        [Fact]
        public async Task Not_booked_after_an_order_of_ours_is_still_refused_with_the_not_booked_prefix()
        {
            _marks.Marked.Add(BookingId);
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Failed"));

            Assert.StartsWith(CoreFaresProvider.NotBookedTicketPrefix, ErrorOf(await Ticket()));
        }

        [Theory]
        [InlineData("Reserved")]
        [InlineData("")]
        public async Task An_undocumented_status_is_answered_in_progress_never_refused(string status)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking(status));

            Assert.Equal(TicketingResponseStatus.InProgress, Answer(await Ticket()).Status);
            Assert.Equal((0, 1), (Calls(TicketOrderPath), Calls(GetBookingPath)));
        }

        [Fact]
        public async Task Without_a_CoreFares_login_nothing_is_sent_and_the_answer_is_retryable_so_held_money_stays()
        {
            // QGKTSZ 2026-12-17: the follow-up job's session had no login while CoreFares was still issuing the order.
            var provider = ConfiguredProvider.Over(_handler, ticketOrderMarks: _marks);
            provider.providerSessionData.UserName = null!;
            provider.providerSessionData.Password = null!;

            var error = ErrorOf(await provider.Ticket(Itinerary(), new Dictionary<string, string>(), string.Empty));

            Assert.Equal(CoreFaresProvider.TicketNotConfiguredMessage, error);
            Assert.Empty(_handler.Requests);
            Assert.True(CoreFaresProvider.IsRetryableTicketRefusal(error));
        }

        [Theory]
        [InlineData(CoreFaresTicketingService.NotReadMessage, true)]
        [InlineData(CoreFaresTicketingService.NotSignedInMessage, true)]
        [InlineData(CoreFaresTicketingService.NotMarkedMessage, true)]
        [InlineData(CoreFaresProvider.TicketNotConfiguredMessage, true)]   // our settings missing: never CoreFares' word (QGKTSZ)
        [InlineData(CoreFaresProvider.TicketMissingBookingIdMessage, false)]
        [InlineData(CoreFaresTicketingService.LccMessage, false)]
        [InlineData(CoreFaresProvider.NotBookedTicketPrefix + " (status Failed). Nothing was ticketed.", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Only_refusals_that_say_nothing_about_the_booking_are_retryable(string? error, bool retryable)
            => Assert.Equal(retryable, CoreFaresProvider.IsRetryableTicketRefusal(error));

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
        public async Task Every_ticket_carries_a_fare_row_list_even_without_segments()
        {
            // The Airline API's save adds every ticket's PtcDetail; a null list threw and the Ticketed booking was not saved (9KWD74).
            LoggedIn().Enqueue(HttpStatusCode.OK, Booking("Ticketed"));

            var ticket = Assert.Single(Answer(await Ticket()).Tickets);

            Assert.NotNull(ticket.PtcDetail);
            Assert.Empty(ticket.PtcDetail);
        }

        /// <summary>XNB-AUH-BOM, one journey (group 0), with what search showed: never what is saved.</summary>
        private static FlightItinerary XnbBomItinerary(params FlightPassenger[] passengers)
        {
            var itinerary = Itinerary(passengers);
            itinerary.Segments = new[]
            {
                new FlightInfo { Group = 0, SegmentId = 0, Origin = new Airport { AirportCode = "XNB" }, Destination = new Airport { AirportCode = "AUH" },
                    DefaultBaggage = "SEARCH", CarryOnBaggage = "SEARCH" },
                new FlightInfo { Group = 0, SegmentId = 1, Origin = new Airport { AirportCode = "AUH" }, Destination = new Airport { AirportCode = "BOM" },
                    DefaultBaggage = "SEARCH", CarryOnBaggage = "SEARCH" }
            };
            return itinerary;
        }

        /// <summary>A Ticketed GetBooking for Arun with the given <c>airBaggageDetails</c> rows (paxType, cityPair, checked, cabin).</summary>
        private static string TicketedWithBaggage(params (string Pax, string Pair, string Checked, string Cabin)[] rows) =>
            Booking("Ticketed").Replace("\"isPriceChange\":false}", "\"isPriceChange\":false,\"airBaggageDetails\":[" + string.Join(",", rows.Select(r =>
                "{\"paxType\":\"" + r.Pax + "\",\"cityPair\":\"" + r.Pair + "\",\"baggageInfo\":\"" + r.Checked + "\",\"cabinBaggageInfo\":\"" + r.Cabin + "\"}")) + "]}");

        [Fact]
        public async Task The_baggage_saved_is_what_GetBooking_booked_per_flight_never_search_s()
        {
            var itinerary = XnbBomItinerary();
            LoggedIn().Enqueue(HttpStatusCode.OK, TicketedWithBaggage(("ADT", "XNBAUH", "35 KG", "SB"), ("ADT", "AUHBOM", "30 KG", "7 KG")));

            var rows = Assert.Single(Answer(await Ticket(itinerary)).Tickets).PtcDetail;

            Assert.Equal(new[] { (0, "XNB", "AUH", "35 KG", "Standard Baggage"), (1, "AUH", "BOM", "30 KG", "7 KG") },
                rows.Select(r => (r.SegmentId, r.NVA, r.NVB, r.Baggage, r.CarryOnBaggage)));
            Assert.All(rows, r => Assert.Equal(("ADT", ""), (r.PaxType, r.FareBasis)));
            Assert.Equal("Standard Baggage,7 KG", itinerary.Passenger[0].CabinBaggage);
        }

        [Fact]
        public async Task A_journey_wide_GetBooking_row_covers_each_of_its_flights()
        {
            var itinerary = XnbBomItinerary();
            LoggedIn().Enqueue(HttpStatusCode.OK, TicketedWithBaggage(("ADT", "XNBBOM", "35 KG", "SB")));

            var rows = Assert.Single(Answer(await Ticket(itinerary)).Tickets).PtcDetail;

            Assert.Equal(new[] { "35 KG", "35 KG" }, rows.Select(r => r.Baggage));
        }

        [Fact]
        public async Task Without_a_GetBooking_row_for_the_flight_and_pax_type_no_bag_is_saved_and_the_passenger_page_hand_bag_stays()
        {
            var itinerary = XnbBomItinerary();
            itinerary.Passenger[0].CabinBaggage = "10 Kg / 1PC";
            LoggedIn().Enqueue(HttpStatusCode.OK, TicketedWithBaggage(("CHD", "XNBAUH", "20 KG", "SB")));

            var rows = Assert.Single(Answer(await Ticket(itinerary)).Tickets).PtcDetail;

            Assert.All(rows, r => Assert.Equal(("", "As Per Airline Policy"), (r.Baggage, r.CarryOnBaggage)));
            Assert.Equal("10 Kg / 1PC", itinerary.Passenger[0].CabinBaggage);
        }

        [Fact]
        public async Task A_flight_GetBooking_names_no_hand_bag_for_keeps_the_passenger_page_entry()
        {
            var itinerary = XnbBomItinerary();
            itinerary.Passenger[0].CabinBaggage = "7 Kg,8 Kg";
            LoggedIn().Enqueue(HttpStatusCode.OK, TicketedWithBaggage(("ADT", "XNBAUH", "35 KG", "SB"), ("ADT", "AUHBOM", "30 KG", "")));

            await Ticket(itinerary);

            Assert.Equal("Standard Baggage,8 Kg", itinerary.Passenger[0].CabinBaggage);
        }

        [Theory]
        [InlineData("CNN")]
        [InlineData("CHD")]
        public void A_child_takes_the_child_row_whichever_code_CoreFares_uses(string code)
        {
            var segments = XnbBomItinerary().Segments;
            var rows = new List<CoreFaresBaggage> { new() { PaxType = "ADT", CityPair = "XNBAUH", BaggageInfo = "35 KG" }, new() { PaxType = code, CityPair = "XNBAUH", BaggageInfo = "20 KG" } };

            Assert.Equal("20 KG", CoreFaresTicketMapper.BookedBaggage(rows, "CHD", segments[0], segments)!.BaggageInfo);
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
