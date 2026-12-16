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
    public class BookingTests
    {
        private const string SearchId = "cb4ae8ad-a2e1-4f62-80f5-cd7f951023a4";
        private const long OptionId = 3536;
        private const string Correlation = "search-corr-7";
        private const long BookingId = 48560;
        private const string Reference = "CFR022652783";

        private readonly FakeHttpHandler _handler = new();

        private static CoreFaresJourneyKey Key => new(SearchId, OptionId, Correlation);

        private CoreFaresProvider Provider() => ConfiguredProvider.Over(_handler);

        private static string Facts(bool isPreBook = false, bool? isLcc = false, decimal totalFare = 3050.63m, params string[] requirement) =>
            JsonSerializer.Serialize(new CoreFaresValidationFacts
            {
                JourneyKey = Key.Format(),
                IsPreBook = isPreBook,
                IsLcc = isLcc,
                TotalFare = totalFare,
                BookingRequirement = requirement.ToList()
            }, CoreFaresApiClient.JsonOptions);

        private static FlightPassenger Pax(PassengerType type = PassengerType.Adult, string? docType = "P") => new()
        {
            Title = "Mr.",
            FirstName = "Arun",
            LastName = "Kumar",
            Gender = Gender.Male,
            Type = type,
            DateOfBirth = new DateTime(1990, 5, 1),
            Nationality = new Country { CountryCode = "in" },
            Country = new Country { CountryCode = "IN" },
            PassportNo = "Z1234567",
            DocType = docType,
            PassportExpiry = new DateTime(2031, 1, 15),
            Email = "arun@example.com",
            CellPhone = "+91 98765-43210",
            IsLeadPax = type == PassengerType.Adult
        };

        private static FlightItinerary Itinerary(params FlightPassenger[] passengers) =>
            new() { Passenger = passengers.Length == 0 ? new[] { Pax() } : passengers };

        private static string BookingBody(string status, long bookingId = BookingId, string? pnr = "CTO93T", string? airlinePnr = "DCDQ",
            string? errorMessage = null, string segmentsName = "flightSegments", string? ticket = null)
        {
            string Text(string? value) => value == null ? "null" : JsonSerializer.Serialize(value);
            string tickets = ticket == null ? "" : "{\"ticketNumber\":" + Text(ticket) + "}";
            return "{\"statusCode\":200,\"message\":\"POST Request successful.\",\"result\":{" +
                "\"flightPassengerList\":[{\"bookingId\":" + bookingId + ",\"referenceNumber\":\"" + Reference + "\",\"paxId\":1," +
                "\"firstName\":\"ARUN\",\"lastName\":\"KUMAR\",\"paxType\":\"ADT\",\"tickets\":[" + tickets + "]}]," +
                "\"clientflightDetails\":[{\"status\":\"" + status + "\",\"pnr\":" + Text(pnr) + ",\"validatingCarrier\":\"6E\",\"totalFare\":3050.63," +
                "\"isPriceChange\":false,\"isLCC\":false,\"tktTimeLimit\":\"2026-12-20T23:59:00\",\"" + segmentsName + "\":[{\"airlinePnr\":" + Text(airlinePnr) + "}]}]," +
                "\"errorMessage\":" + Text(errorMessage) + ",\"errorDetails\":null}}";
        }

        private static string PreBookBody(string? token = "tok-1", decimal updatedTotal = 3050.63m, bool isPriceChange = false) =>
            "{\"statusCode\":200,\"result\":{\"confirmToken\":" + (token == null ? "null" : "\"" + token + "\"") +
            ",\"updatedTotalFare\":" + updatedTotal.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            ",\"isPriceChange\":" + (isPriceChange ? "true" : "false") + "}}";

        private FakeHttpHandler LoggedIn() => _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk);

        private async Task<BookingResponse> Book(string? facts = null, FlightItinerary? itinerary = null, bool payNow = false)
        {
            var provider = Provider();
            if (payNow)
            {
                provider.AllowTicketAtBooking();
            }

            var answer = Assert.IsType<ApiOkResponse>(await provider.Booking(itinerary ?? Itinerary(), facts ?? Facts(), new SessionData()));
            return Assert.IsType<BookingResponse>(answer.Result);
        }

        private IEnumerable<RecordedRequest> SupplierCalls(string path) => _handler.Requests.Where(r => r.Uri.Contains(path, StringComparison.Ordinal));

        // ---- Book → held ----

        [Fact]
        public async Task Book_sends_the_option_and_passengers_under_the_search_correlation_id()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked"));

            await Book();

            var book = Assert.Single(SupplierCalls("/Air/Book"));
            Assert.Equal(("POST", "Bearer jwt-1", Correlation), (book.Method, book.Authorization, book.Correlation));
            using var body = JsonDocument.Parse(book.Body!);
            var root = body.RootElement;
            Assert.Equal(SearchId, root.GetProperty("searchIdentifier").GetString());
            Assert.Equal(OptionId, root.GetProperty("flightOptionId").GetInt64());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("brandId").ValueKind);
            var pax = root.GetProperty("flightPassengerList")[0];
            Assert.Equal("Mr", pax.GetProperty("title").GetString());
            Assert.Equal("Arun", pax.GetProperty("firstName").GetString());
            Assert.Equal("1990-05-01", pax.GetProperty("dob").GetString());
            Assert.Equal("M", pax.GetProperty("gender").GetString());
            Assert.Equal("ADT", pax.GetProperty("paxType").GetString());
            Assert.Equal("IN", pax.GetProperty("passengerNationality").GetString());
            Assert.Equal("Z1234567", pax.GetProperty("passportNumber").GetString());
            Assert.Equal("2031-01-15", pax.GetProperty("passportDOE").GetString());
            Assert.Equal("IN", pax.GetProperty("passportIssuedCountry").GetString());
            Assert.Equal("919876543210", pax.GetProperty("mobile").GetString());
            Assert.False(pax.TryGetProperty("documentName", out _));
            Assert.False(pax.TryGetProperty("passportDOI", out _)); // no issue date: left out, not sent empty
        }

        [Fact]
        public async Task Booked_is_a_hold_with_the_CoreFares_handles_on_the_itinerary()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked"));
            var itinerary = Itinerary();

            var response = await Book(itinerary: itinerary);

            Assert.Equal(BookingResponseStatus.Successful, response.Status);
            Assert.Equal(("CTO93T", Reference), (response.PNR, response.ConfirmationNo));
            Assert.Equal("CTO93T", itinerary.PNR);
            Assert.Equal("48560", itinerary.SupplierLocatorCode);
            Assert.Equal(Reference, itinerary.TicketAdvisory);
            Assert.Equal(CoreFaresBookingMapper.HoldBookingStatusId, itinerary.BookingStatusId);
            Assert.Equal(new DateTime(2026, 12, 20, 23, 59, 0), itinerary.LastTicketDate);
        }

        [Theory]
        [InlineData(null, "DCDQ", "DCDQ")]
        [InlineData(null, null, Reference)]
        [InlineData("  ", " ", Reference)]
        public async Task Pnr_falls_back_to_the_airline_pnr_then_the_CoreFares_reference(string? pnr, string? airlinePnr, string expected)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked", pnr: pnr, airlinePnr: airlinePnr, segmentsName: "airFlightSegments"));

            Assert.Equal(expected, (await Book()).PNR);
        }

        // ---- pre-book fares: PreBook only from BookSSR ----

        [Fact]
        public async Task A_pre_book_fare_without_BookSSRs_token_is_refused_and_nothing_is_sent()
        {
            var response = await Book(Facts(isPreBook: true));

            Assert.Equal((BookingResponseStatus.Failed, CoreFaresBookingService.NoPreBookTokenMessage), (response.Status, response.Error));
            Assert.Empty(SupplierCalls("/Air/PreBook")); // the booking never pre-books itself
            Assert.Empty(SupplierCalls("/Air/ConfirmBook"));
            Assert.Empty(SupplierCalls("/Air/Book"));
        }

        // ---- one GetBooking after the booking (design doc §7h) ----

        [Fact]
        public async Task Book_is_followed_by_exactly_one_GetBooking_and_Booked_there_is_held()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("BookingInProcess", pnr: null)).Enqueue(HttpStatusCode.OK, BookingBody("Booked"));

            var response = await Book();

            Assert.Equal(BookingResponseStatus.Successful, response.Status);
            var read = Assert.Single(SupplierCalls("/Air/GetBooking/48560"));
            Assert.Equal(("GET", Correlation, (string?)null), (read.Method, read.Correlation, read.Body));
            Assert.Single(SupplierCalls("/Air/Book"));
        }

        [Fact]
        public async Task Booked_at_Book_is_still_read_once()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked")).Enqueue(HttpStatusCode.OK, BookingBody("Booked"));

            Assert.Equal(BookingResponseStatus.Successful, (await Book()).Status);
            Assert.Single(SupplierCalls("/Air/GetBooking/48560"));
        }

        [Fact]
        public async Task An_unanswered_GetBooking_keeps_the_Book_answer()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked")).Enqueue(HttpStatusCode.InternalServerError, "oops");

            Assert.Equal(BookingResponseStatus.Successful, (await Book()).Status);
        }

        [Theory]
        [InlineData("Pending")]
        [InlineData("BookingInProcess")]
        public async Task Still_being_confirmed_after_the_one_read_is_answered_pending_with_its_booking_id_and_never_read_again(string status)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody(status)).Enqueue(HttpStatusCode.OK, BookingBody(status));

            var itinerary = Itinerary();
            var response = await Book(itinerary: itinerary);

            // NoStatus: an unknown outcome to the attempt journal; the API saves it InProgress and its follow-up job confirms it.
            Assert.Equal((BookingResponseStatus.NoStatus, "CTO93T", Reference), (response.Status, response.PNR, response.ConfirmationNo));
            Assert.Equal(("CTO93T", "48560", Reference), (itinerary.PNR, itinerary.SupplierLocatorCode, itinerary.TicketAdvisory));
            Assert.StartsWith(CoreFaresBookingMapper.PendingMessagePrefix, response.Error);
            Assert.Contains(Reference, response.Error);
            Assert.Single(SupplierCalls("/Air/GetBooking/"));
            Assert.Single(SupplierCalls("/Air/Book"));
        }

        [Fact]
        public async Task A_pending_booking_without_a_PNR_is_answered_with_its_booking_id_as_PNR()
        {
            string pending = BookingBody("Pending", pnr: null, airlinePnr: null).Replace(Reference, string.Empty);
            LoggedIn().Enqueue(HttpStatusCode.OK, pending).Enqueue(HttpStatusCode.OK, pending);

            var response = await Book();

            Assert.Equal((BookingResponseStatus.NoStatus, "48560"), (response.Status, response.PNR));
        }

        [Theory]
        [InlineData("UnConfirmed")]
        [InlineData("Failed")]
        public async Task Not_confirmed_at_the_one_read_after_a_pending_Book_is_a_refusal(string status)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Pending")).Enqueue(HttpStatusCode.OK, BookingBody(status));

            var response = await Book();

            Assert.Equal(BookingResponseStatus.Failed, response.Status);
            Assert.Contains(status, response.Error);
        }

        [Fact]
        public async Task Tickets_on_a_hold_are_an_unknown_outcome()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("TicketInProcess")).Enqueue(HttpStatusCode.OK, BookingBody("Ticketed"));

            await Assert.ThrowsAsync<CoreFaresBookingOutcomeUnknownException>(() => Book());
        }

        // ---- refusals and unknown outcomes ----

        [Theory]
        [InlineData("UnConfirmed")]
        [InlineData("Failed")]
        public async Task Not_confirmed_by_CoreFares_is_a_refusal_with_its_reason(string status)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody(status, errorMessage: "Seats not available"));

            var response = await Book();

            Assert.Equal(BookingResponseStatus.Failed, response.Status);
            Assert.Contains(status, response.Error);
            Assert.Contains("Seats not available", response.Error);
            Assert.Contains("Nothing was booked", response.Error);
        }

        [Fact]
        public async Task An_HTTP_refusal_is_a_refusal_with_CoreFares_text()
        {
            LoggedIn().Enqueue(HttpStatusCode.BadRequest, "{\"statusCode\":400,\"message\":\"Invalid passenger details\"}");

            var response = await Book();

            Assert.Equal(BookingResponseStatus.Failed, response.Status);
            Assert.Contains("Invalid passenger details", response.Error);
            Assert.Contains("HTTP 400", response.Error);
        }

        [Theory]
        [InlineData(HttpStatusCode.InternalServerError, "oops")]
        [InlineData(HttpStatusCode.RequestTimeout, "")]
        [InlineData(HttpStatusCode.OK, "not json")]
        [InlineData(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":null}")]
        public async Task An_unproven_Book_answer_is_an_unknown_outcome_and_Book_is_never_resent(HttpStatusCode status, string body)
        {
            LoggedIn().Enqueue(status, body);

            await Assert.ThrowsAsync<CoreFaresBookingOutcomeUnknownException>(() => Book());
            Assert.Single(SupplierCalls("/Air/Book"));
        }

        [Fact]
        public async Task A_Book_that_passes_its_deadline_is_an_unknown_outcome()
        {
            LoggedIn().EnqueueFailure(new TaskCanceledException("deadline"));

            await Assert.ThrowsAsync<CoreFaresBookingOutcomeUnknownException>(() => Book());
            Assert.Single(SupplierCalls("/Air/Book"));
        }

        [Theory]
        [InlineData("Reserved")]
        [InlineData("")]
        public async Task An_undocumented_status_is_an_unknown_outcome(string status)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody(status));

            await Assert.ThrowsAsync<CoreFaresBookingOutcomeUnknownException>(() => Book());
        }

        [Fact]
        public async Task Booked_without_a_booking_id_is_an_unknown_outcome()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked", bookingId: 0));

            await Assert.ThrowsAsync<CoreFaresBookingOutcomeUnknownException>(() => Book());
        }

        [Fact]
        public async Task A_401_on_Book_logs_in_again_and_sends_once_more()
        {
            LoggedIn().Enqueue(HttpStatusCode.Unauthorized, "")
                .Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk)
                .Enqueue(HttpStatusCode.OK, BookingBody("Booked"));

            Assert.Equal(BookingResponseStatus.Successful, (await Book()).Status);
            Assert.Equal(2, SupplierCalls("/Air/Book").Count());
        }

        [Fact]
        public async Task A_failed_login_sends_nothing_and_says_so()
        {
            _handler.Enqueue(HttpStatusCode.InternalServerError, "down");

            var response = await Book();

            Assert.Equal(CoreFaresBookingService.NotSignedInMessage, response.Error);
            Assert.Empty(SupplierCalls("/Air/Book"));
        }

        // ---- refused before any call ----

        // ---- LCC: Pay Now only, Book issues the ticket (design doc §7i) ----

        /// <summary>An LCC itinerary as the API builds it on EVERY path, Hold included: IsLCC comes from the search result.</summary>
        private static FlightItinerary LccFare()
        {
            var itinerary = Itinerary();
            itinerary.IsLCC = true;
            itinerary.ValidatingAirlineCode = "6E";
            return itinerary;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)] // RP-1: the itinerary of a Hold is IsLCC from search, which is no Pay Now proof
        public async Task An_LCC_fare_is_never_held(bool isLccFromSearch)
        {
            var itinerary = isLccFromSearch ? LccFare() : Itinerary();

            var response = await Book(Facts(isLcc: true), itinerary);

            Assert.Equal((BookingResponseStatus.Failed, CoreFaresProvider.LccNotHeldMessage), (response.Status, response.Error));
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task The_Pay_Now_permission_covers_one_booking_only()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("BookingInProcess")).Enqueue(HttpStatusCode.OK, BookingBody("Ticketed", ticket: "CTO93T"));
            var provider = Provider();
            provider.AllowTicketAtBooking();
            await provider.Booking(LccFare(), Facts(isLcc: true), new SessionData());
            int callsAfterPayNow = _handler.Requests.Count;

            var again = (BookingResponse)((ApiOkResponse)await provider.Booking(LccFare(), Facts(isLcc: true), new SessionData())).Result;

            Assert.Equal((BookingResponseStatus.Failed, CoreFaresProvider.LccNotHeldMessage), (again.Status, again.Error));
            Assert.Equal(callsAfterPayNow, _handler.Requests.Count);
        }

        [Fact]
        public async Task A_fare_Validate_did_not_type_as_LCC_or_not_is_refused_before_any_call()
        {
            var response = await Book(Facts(isLcc: null), LccFare(), payNow: true);

            Assert.Equal((BookingResponseStatus.Failed, CoreFaresProvider.PriceAgainMessage), (response.Status, response.Error));
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task Pay_Now_of_an_LCC_fare_books_once_and_is_issued_with_the_tickets_of_that_one_GetBooking()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("BookingInProcess")).Enqueue(HttpStatusCode.OK, BookingBody("Ticketed", ticket: "CTO93T"));
            var itinerary = LccFare();
            var provider = Provider();
            provider.AllowTicketAtBooking();

            var response = (BookingResponse)((ApiOkResponse)await provider.Booking(itinerary, Facts(isLcc: true), new SessionData())).Result;

            Assert.Equal((BookingResponseStatus.Successful, "CTO93T"), (response.Status, response.PNR));
            Assert.Equal("CTO93T", Assert.Single(provider.IssuedTickets!).TicketNumber); // ticket number = airline PNR on LCC
            Assert.Empty(SupplierCalls("/Air/TicketOrder"));
            Assert.Equal((BookingId.ToString(), Reference), (itinerary.SupplierLocatorCode, itinerary.TicketAdvisory));
            Assert.NotEqual(CoreFaresBookingMapper.HoldBookingStatusId, itinerary.BookingStatusId); // ticketed, never a hold
            Assert.Single(SupplierCalls("/Air/Book"));
            Assert.Single(SupplierCalls("/Air/GetBooking/"));
        }

        [Fact]
        public async Task An_LCC_booking_ticketed_without_a_number_for_every_passenger_is_pending_not_issued()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("BookingInProcess")).Enqueue(HttpStatusCode.OK, BookingBody("Ticketed"));
            var provider = Provider();
            provider.AllowTicketAtBooking();

            var response = (BookingResponse)((ApiOkResponse)await provider.Booking(LccFare(), Facts(isLcc: true), new SessionData())).Result;

            Assert.Equal(BookingResponseStatus.NoStatus, response.Status);
            Assert.Null(provider.IssuedTickets);
        }

        [Theory]
        [InlineData("Booked")] // LCC: a step on the way, CoreFares tickets it itself
        [InlineData("BookingInProcess")]
        [InlineData("Pending")]
        [InlineData("TicketInProcess")]
        public async Task An_LCC_booking_not_yet_ticketed_after_the_one_read_is_pending_for_the_follow_up(string status)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("BookingInProcess")).Enqueue(HttpStatusCode.OK, BookingBody(status));

            var response = await Book(Facts(isLcc: true), LccFare(), payNow: true);

            Assert.Equal(BookingResponseStatus.NoStatus, response.Status);
            Assert.StartsWith(CoreFaresBookingMapper.PendingMessagePrefix, response.Error);
        }

        [Fact]
        public async Task An_LCC_booking_CoreFares_did_not_confirm_is_refused()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("BookingInProcess")).Enqueue(HttpStatusCode.OK, BookingBody("UnConfirmed"));

            Assert.Equal(BookingResponseStatus.Failed, (await Book(Facts(isLcc: true), LccFare(), payNow: true)).Status);
        }

        [Fact]
        public async Task A_non_LCC_fare_marked_by_Pay_Now_is_still_held_not_issued()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked")).Enqueue(HttpStatusCode.OK, BookingBody("Booked"));
            var itinerary = LccFare();

            Assert.Equal(BookingResponseStatus.Successful, (await Book(Facts(isLcc: false), itinerary, payNow: true)).Status);
            Assert.Equal(CoreFaresBookingMapper.HoldBookingStatusId, itinerary.BookingStatusId);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("JOURNEY-KEY-ONLY")]
        [InlineData("{\"isPreBook\":false,\"isLCC\":false}")]
        public async Task A_fare_that_was_not_repriced_is_refused(string? transactionIdentifier)
        {
            var answer = (BookingResponse)((ApiOkResponse)await Provider().Booking(Itinerary(), transactionIdentifier!, new SessionData())).Result;

            Assert.Equal(CoreFaresProvider.PriceAgainMessage, answer.Error);
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task A_required_passport_detail_missing_is_refused_without_names()
        {
            var pax = Pax();
            pax.PassportExpiry = default;
            pax.Country = null!;

            var response = await Book(Facts(requirement: "Passport"), Itinerary(Pax(), pax));

            Assert.Equal(BookingResponseStatus.Failed, response.Status);
            Assert.Equal("Passenger 2: passport expiry date is required. Passenger 2: passport issuing country is required.", response.Error);
            Assert.DoesNotContain("Arun", response.Error);
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task PassportWithIssueDate_needs_the_issue_date()
        {
            var response = await Book(Facts(requirement: "PassportWithIssueDate"));

            Assert.Equal("Passenger 1: passport issue date is required.", response.Error);
        }

        [Fact]
        public async Task A_national_id_is_sent_as_an_identity_document()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked"));

            await Book(itinerary: Itinerary(Pax(docType: "I")));

            using var body = JsonDocument.Parse(Assert.Single(SupplierCalls("/Air/Book")).Body!);
            var pax = body.RootElement.GetProperty("flightPassengerList")[0];
            Assert.Equal(("NationalId", "Z1234567", "2031-01-15"),
                (pax.GetProperty("documentName").GetString(), pax.GetProperty("documentNumber").GetString(), pax.GetProperty("documentExpiry").GetString()));
            Assert.False(pax.TryGetProperty("passportNumber", out _));
        }

        [Fact]
        public async Task A_national_id_is_not_accepted_when_a_passport_is_required()
        {
            var response = await Book(Facts(requirement: "Passport"), Itinerary(Pax(docType: "I")));

            Assert.StartsWith("Passenger 1: a passport is required", response.Error);
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task Mandatory_passenger_fields_are_checked()
        {
            var pax = Pax();
            pax.FirstName = " ";
            pax.Gender = Gender.Null;
            pax.Nationality = new Country { CountryCode = "IND" };

            var response = await Book(itinerary: Itinerary(pax));

            Assert.Equal("Passenger 1: first name is required. Passenger 1: gender is required. Passenger 1: nationality is required.", response.Error);
        }

        [Fact]
        public async Task Child_and_infant_types_are_sent()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked"));

            await Book(itinerary: Itinerary(Pax(), Pax(PassengerType.Child), Pax(PassengerType.Infant)));

            using var body = JsonDocument.Parse(Assert.Single(SupplierCalls("/Air/Book")).Body!);
            Assert.Equal(new[] { "ADT", "CHD", "INF" },
                body.RootElement.GetProperty("flightPassengerList").EnumerateArray().Select(p => p.GetProperty("paxType").GetString()));
        }
    }
}
