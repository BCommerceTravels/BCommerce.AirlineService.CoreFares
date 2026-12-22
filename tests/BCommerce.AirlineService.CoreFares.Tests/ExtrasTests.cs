using System.Globalization;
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
    /// <summary>Extra baggage from Validate, GetBaggageDetails, BookSSR (PreBook) and the booking that uses its token.</summary>
    public class ExtrasTests
    {
        private const string SearchId = "f331ba65-eed9-430c-acd3-c855e8756259";
        private const long OptionId = 1;
        private const string Correlation = "search-corr-9";
        private const decimal FareTotal = 341.71m;
        private const string Bag20 = "OB_BAGGAGE_20KG";
        private const string ReturnBag20 = "IB_BAGGAGE_20KG";

        private readonly FakeHttpHandler _handler = new();
        private readonly FakePreBookStore _store = new();

        private static CoreFaresJourneyKey Key => new(SearchId, OptionId, Correlation);

        private static string PreBookKey => $"CoreFaresPreBook:session-1:{SearchId}:{OptionId}";

        private CoreFaresProvider Provider(ICoreFaresPreBookStore? store = null) => ConfiguredProvider.Over(_handler, preBookStore: store ?? _store);

        private static CoreFaresAncillary Extra(string code, decimal price, int segmentIndex = -1, string? name = "OutBoundBaggage") =>
            new() { ProductCode = code, ProductName = name, Price = price, SegmentIndex = segmentIndex };

        private static List<CoreFaresAncillary> Offered() => new() { Extra("OB_BAGGAGE_5KG", 216m), Extra(Bag20, 861m) };

        private static string Facts(bool isPreBook = true, bool? isLcc = false, List<CoreFaresAncillary>? offered = null, CoreFaresJourneyKey? key = null) =>
            JsonSerializer.Serialize(new CoreFaresValidationFacts
            {
                JourneyKey = (key ?? Key).Format(),
                IsPreBook = isPreBook,
                IsLcc = isLcc,
                TotalFare = FareTotal,
                Ancillaries = offered ?? Offered()
            }, CoreFaresApiClient.JsonOptions);

        private static FlightPassenger Pax(string? bags = null, PassengerType type = PassengerType.Adult, string firstName = "Arun") => new()
        {
            Title = "Mr",
            FirstName = firstName,
            LastName = "Kumar",
            Gender = Gender.Male,
            Type = type,
            DateOfBirth = type == PassengerType.Infant ? new DateTime(2026, 1, 1) : new DateTime(1990, 5, 1),
            Nationality = new Country { CountryCode = "IN" },
            Email = "arun@example.com",
            CellPhone = "9876543210",
            IsLeadPax = type == PassengerType.Adult,
            BaggageCode = bags,
            BaggageType = bags
        };

        private static FlightItinerary Itinerary(params FlightPassenger[] passengers) => new() { Passenger = passengers.Length == 0 ? new[] { Pax() } : passengers };

        private static SearchResult Fare(string facts) => new() { TransactionIdentifier = facts, FlightGuId = "guid-1" };

        private static string PreBookBody(string? token = "tok-1", decimal updatedTotal = FareTotal, bool isPriceChange = false) =>
            "{\"statusCode\":200,\"result\":{\"confirmToken\":" + (token == null ? "null" : "\"" + token + "\"") +
            ",\"updatedTotalFare\":" + updatedTotal.ToString(CultureInfo.InvariantCulture) + ",\"isPriceChange\":" + (isPriceChange ? "true" : "false") + "}}";

        private const string BookedBody = "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[{\"bookingId\":48560,\"referenceNumber\":\"CFR1\",\"paxId\":1}]," +
            "\"clientflightDetails\":[{\"status\":\"Booked\",\"pnr\":\"CTO93T\",\"totalFare\":341.71,\"tktTimeLimit\":\"2026-12-20T23:59:00\",\"flightSegments\":[]}]}}";

        private FakeHttpHandler LoggedIn() => _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk);

        private IEnumerable<RecordedRequest> Calls(string path) => _handler.Requests.Where(r => r.Uri.EndsWith(path, StringComparison.Ordinal));

        private static JsonElement FirstPassenger(RecordedRequest request) =>
            JsonDocument.Parse(request.Body!).RootElement.GetProperty("flightPassengerList")[0];

        private static FlightInfo Segment(string key, string from, string to) => new()
        {
            FareInfoKey = key,
            Origin = new Airport { AirportCode = from },
            Destination = new Airport { AirportCode = to }
        };

        private static FlightInfo[][] OneWayConnection() => new[] { new[] { Segment("1", "DEL", "BOM"), Segment("2", "BOM", "DXB") } };

        private static FlightInfo[][] RoundTrip() => new[] { new[] { Segment("1", "DEL", "DXB") }, new[] { Segment("2", "DXB", "BOM"), Segment("3", "BOM", "DEL") } };

        // ---- Baggage rows (mapper) ----

        [Fact]
        public void A_whole_direction_extra_is_one_row_on_the_first_segment_so_a_connection_does_not_double_it()
        {
            var rows = CoreFaresBaggageMapper.Map(new[] { Extra(Bag20, 861m) }, OneWayConnection(), "AED", out var skipped);

            var row = Assert.Single(rows);
            Assert.Empty(skipped);
            Assert.Equal((Bag20, Bag20, 861m, "AED"), (row.BaggageCode, row.AncillaryKey, row.BaggageCharge, row.CurrencyCode));
            Assert.Equal((1, "DEL", "DXB"), (row.SegmentId, row.Departure, row.Arrival)); // the whole direction's cities
            Assert.Equal(("Extra baggage 20 KG", "20 KG"), (row.BaggageDescription, row.BaggageWeight));
            Assert.Equal(1L, row.AncillaryType);
            Assert.Equal("OB_BAGGAGE_20KG:861", row.BagaggeDropdownKey);
            Assert.Null(row.PassengerType);
        }

        [Fact]
        public void On_a_round_trip_onward_and_return_extras_go_on_their_own_direction()
        {
            var rows = CoreFaresBaggageMapper.Map(new[] { Extra(Bag20, 861m), Extra(ReturnBag20, 900m, name: "InBoundBaggage") }, RoundTrip(), "AED", out _);

            Assert.Equal(new[] { (Bag20, 1, "DEL", "DXB"), (ReturnBag20, 2, "DXB", "DEL") },
                rows.Select(r => (r.BaggageCode, r.SegmentId, r.Departure, r.Arrival)));
        }

        [Fact]
        public void The_direction_is_read_from_the_product_name_when_the_code_has_no_prefix()
        {
            var rows = CoreFaresBaggageMapper.Map(new[] { Extra("BAG20", 500m, name: "InBoundBaggage") }, RoundTrip(), "AED", out _);

            Assert.Equal(2, Assert.Single(rows).SegmentId);
        }

        [Fact]
        public void An_extra_whose_direction_cannot_be_told_is_left_out_never_guessed()
        {
            var offered = new[]
            {
                Extra("BAGGAGE_20KG", 861m, name: "Baggage"), // no direction marker
                Extra(ReturnBag20, 900m, name: "InBoundBaggage") // a return extra on a one-way fare
            };

            var rows = CoreFaresBaggageMapper.Map(offered, OneWayConnection(), "AED", out var skipped);

            Assert.Empty(rows);
            Assert.Equal(2, skipped.Count);
        }

        [Fact]
        public void A_per_segment_extra_goes_on_its_own_segment()
        {
            var rows = CoreFaresBaggageMapper.Map(new[] { Extra("XBAG_10KG", 300m, segmentIndex: 1) }, OneWayConnection(), "AED", out _);

            Assert.Equal((2, "BOM", "DXB"), (Assert.Single(rows).SegmentId, rows[0].Departure, rows[0].Arrival));
        }

        [Fact]
        public void A_per_segment_extra_for_a_segment_the_fare_does_not_have_is_left_out()
        {
            var rows = CoreFaresBaggageMapper.Map(new[] { Extra("XBAG_10KG", 300m, segmentIndex: 5) }, OneWayConnection(), "AED", out var skipped);

            Assert.Empty(rows);
            Assert.Single(skipped);
        }

        [Fact]
        public void Segments_without_a_key_and_negative_prices_are_left_out()
        {
            var unkeyed = new[] { new[] { new FlightInfo { Origin = new Airport { AirportCode = "DEL" }, Destination = new Airport { AirportCode = "DXB" } } } };

            Assert.Empty(CoreFaresBaggageMapper.Map(new[] { Extra(Bag20, 861m) }, unkeyed, "AED", out _));
            Assert.Empty(CoreFaresBaggageMapper.Map(new[] { Extra(Bag20, -1m) }, OneWayConnection(), "AED", out _));
        }

        [Fact]
        public void A_code_without_a_weight_is_described_by_its_product_name()
        {
            var row = Assert.Single(CoreFaresBaggageMapper.Map(new[] { Extra("OB_SPORTS", 40m, name: "OutBoundSportsEquipment") }, OneWayConnection(), "AED", out _));

            Assert.Equal(("OutBoundSportsEquipment", null), (row.BaggageDescription, row.BaggageWeight));
        }

        // ---- Reprice flags and GetBaggageDetails (provider) ----

        private static string ValidateBody(bool isPreBook, string ancillaries) =>
            "{\"statusCode\":200,\"result\":[{\"isPriceChange\":false,\"isPreBook\":" + (isPreBook ? "true" : "false") + ",\"ancillaryType\":\"PerItinerary\"," +
            "\"bookingRequirement\":[\"None\"],\"searchIdentifier\":\"" + SearchId + "\",\"flightOptionId\":1,\"validatingCarrier\":\"6E\",\"totalFare\":341.71," +
            "\"isLCC\":false,\"airFlightSegments\":[{\"isReturn\":false,\"origin\":\"DEL\",\"destination\":\"DXB\",\"departureDateTime\":\"2027-01-22T17:35:00\"," +
            "\"arrivalDateTime\":\"2027-01-22T20:25:00\",\"journeyDuration\":\"260\",\"flightNumber\":\"1463\",\"marketingAirline\":\"6E\",\"bookingClass\":\"RR\",\"cabinClass\":\"Economy\"}]," +
            "\"airCalculatedFlightFares\":[{\"singleAdtBaseFare\":37.55,\"singleAdtTax\":304.16,\"adtCount\":1,\"branchCurrency\":\"AED\"}]," +
            "\"ancilliaries\":" + ancillaries + "}]}";

        private const string StagingExtras = "[{\"segmentIndex\":-1,\"productCode\":\"OB_BAGGAGE_3KG\",\"productName\":\"OutBoundBaggage\",\"price\":129.0}," +
            "{\"segmentIndex\":-1,\"productCode\":\"OB_BAGGAGE_20KG\",\"productName\":\"OutBoundBaggage\",\"price\":861.0}]";

        private async Task<SearchResult> Reprice(bool isPreBook, string ancillaries)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, ValidateBody(isPreBook, ancillaries));
            var cached = new SearchResult
            {
                FlightGuId = "guid-1",
                SessionId = "session-1",
                ResultBookingSource = BookingSource.CoreFares,
                JourneySellKey = Key.Format(),
                Request = TestData.OneWay("DEL", "DXB")
            };
            var answer = Assert.IsType<ApiOkResponse>(await Provider().RePrice(cached));
            return Assert.IsType<SearchResult>(answer.Result);
        }

        [Fact]
        public async Task Offered_extras_turn_on_the_baggage_flags_and_are_listed_from_the_stored_facts_without_a_supplier_call()
        {
            var repriced = await Reprice(isPreBook: true, StagingExtras);
            int callsAfterReprice = _handler.Requests.Count;

            Assert.True(repriced.IsBaggageIncluded);
            Assert.True(repriced.IsRequiredAncillary);
            Assert.True(repriced.IsPreBookRequired);

            var answer = Assert.IsType<ApiOkResponse>(await Provider().GetBaggageDetails(repriced));
            var rows = Assert.IsType<List<BaggageResponse>>(answer.Result);

            Assert.Equal(new[] { ("OB_BAGGAGE_3KG", 129m), (Bag20, 861m) }, rows.Select(r => (r.BaggageCode, r.BaggageCharge)));
            Assert.All(rows, row => Assert.Equal(("AED", 1), (row.CurrencyCode, row.SegmentId)));
            Assert.Equal(callsAfterReprice, _handler.Requests.Count);
        }

        [Fact]
        public async Task Without_extras_the_baggage_flags_stay_off_and_pre_book_follows_Validate()
        {
            var repriced = await Reprice(isPreBook: false, "[]");

            Assert.False(repriced.IsBaggageIncluded);
            Assert.False(repriced.IsRequiredAncillary);
            Assert.False(repriced.IsPreBookRequired);
            var rows = Assert.IsType<List<BaggageResponse>>(Assert.IsType<ApiOkResponse>(await Provider().GetBaggageDetails(repriced)).Result);
            Assert.Empty(rows);
        }

        [Fact]
        public async Task Baggage_for_a_fare_that_was_never_repriced_asks_to_price_again()
        {
            var answer = Assert.IsType<ApiErrorResponse>(await Provider().GetBaggageDetails(new SearchResult()));

            Assert.Equal(CoreFaresProvider.BaggagePriceAgainMessage, answer.Error);
        }

        // ---- Extras on Book ----

        [Fact]
        public async Task Book_sends_each_chosen_extra_once_with_the_Validate_price()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookedBody);
            var pax = Pax($"{Bag20},{Bag20}"); // the UI repeats the bag per segment
            pax.Price = new PriceAccounts { BaggageCharge = 1m }; // a client amount is never sent

            await Provider().Booking(Itinerary(pax), Facts(isPreBook: false), new SessionData());

            var extra = Assert.Single(FirstPassenger(Assert.Single(Calls("/Air/Book"))).GetProperty("ancilliaries").EnumerateArray());
            Assert.Equal((Bag20, 861m, -1, "OutBoundBaggage"),
                (extra.GetProperty("productCode").GetString(), extra.GetProperty("price").GetDecimal(), extra.GetProperty("segmentIndex").GetInt32(), extra.GetProperty("productName").GetString()));
        }

        [Fact]
        public async Task A_passenger_without_extras_sends_no_ancillary_list()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookedBody);

            await Provider().Booking(Itinerary(Pax()), Facts(isPreBook: false), new SessionData());

            Assert.False(FirstPassenger(Assert.Single(Calls("/Air/Book"))).TryGetProperty("ancilliaries", out _));
        }

        [Theory]
        [InlineData("OB_BAGGAGE_99KG", PassengerType.Adult)] // not offered by Validate
        [InlineData(Bag20, PassengerType.Infant)] // infants get no extras
        public async Task An_extra_that_cannot_be_sent_refuses_the_booking_before_any_call(string code, PassengerType type)
        {
            var answer = Assert.IsType<ApiOkResponse>(await Provider().Booking(Itinerary(Pax(code, type)), Facts(isPreBook: false), new SessionData()));

            Assert.Equal(BookingResponseStatus.Failed, Assert.IsType<BookingResponse>(answer.Result).Status);
            Assert.Empty(_handler.Requests);
        }

        // ---- BookSSR = PreBook ----

        [Fact]
        public async Task BookSSR_pre_books_with_the_extras_and_keeps_the_token_for_the_booking()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody());
            var itinerary = Itinerary(Pax(Bag20));

            var answer = Assert.IsType<ApiOkResponse>(await Provider().BookSSR(itinerary, Fare(Facts())));

            var response = Assert.IsType<BookingResponse>(answer.Result);
            Assert.Equal(BookingResponseStatus.Successful, response.Status);
            Assert.Same(itinerary, response.FlightItinerary);
            var preBook = Assert.Single(Calls("/Air/PreBook"));
            Assert.Equal(Correlation, preBook.Correlation);
            Assert.Equal(Bag20, FirstPassenger(preBook).GetProperty("ancilliaries")[0].GetProperty("productCode").GetString());
            Assert.Empty(Calls("/Air/ConfirmBook"));
            var record = _store.Records[PreBookKey];
            Assert.Equal("tok-1", record.ConfirmToken);
            Assert.Matches("^[0-9A-F]{64}$", record.PassengersFingerprint); // a hash only: no passenger data is stored
        }

        [Theory]
        [InlineData(341.71, false)] // updatedTotalFare without the extras
        [InlineData(1202.71, false)] // updatedTotalFare with the extras (341.71 + 861)
        public async Task BookSSR_accepts_the_updated_total_with_or_without_the_extras(decimal updatedTotal, bool isPriceChange)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody(updatedTotal: updatedTotal, isPriceChange: isPriceChange));

            Assert.IsType<ApiOkResponse>(await Provider().BookSSR(Itinerary(Pax(Bag20)), Fare(Facts())));
            Assert.True(_store.Records.ContainsKey(PreBookKey));
        }

        // A new price that cannot be taken into the fare (§7j): a total not above the extras (861), or isPriceChange without a total.
        [Theory]
        [InlineData(400.00, false)]
        [InlineData(null, true)]
        public async Task BookSSR_stops_on_a_new_price_it_cannot_take_and_keeps_nothing(double? total, bool isPriceChange)
        {
            string body = total is { } amount
                ? PreBookBody(updatedTotal: (decimal)amount, isPriceChange: isPriceChange)
                : "{\"statusCode\":200,\"result\":{\"confirmToken\":\"tok-1\",\"isPriceChange\":" + (isPriceChange ? "true" : "false") + "}}";
            LoggedIn().Enqueue(HttpStatusCode.OK, body);

            var answer = Assert.IsType<ApiErrorResponse>(await Provider().BookSSR(Itinerary(Pax(Bag20)), Fare(Facts())));

            Assert.Equal(CoreFaresProvider.PreBookPriceChangedMessage, answer.Error);
            Assert.Empty(_store.Records);
            Assert.Empty(Calls("/Air/ConfirmBook"));
        }

        [Theory]
        [InlineData(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":{\"confirmToken\":null}}")]
        [InlineData(HttpStatusCode.OK, "not json")]
        [InlineData(HttpStatusCode.InternalServerError, "oops")]
        public async Task BookSSR_without_a_confirm_token_keeps_nothing(HttpStatusCode status, string body)
        {
            LoggedIn().Enqueue(status, body);

            var answer = Assert.IsType<ApiErrorResponse>(await Provider().BookSSR(Itinerary(), Fare(Facts())));

            Assert.Equal(CoreFaresBookingService.NoConfirmTokenMessage, answer.Error);
            Assert.Empty(_store.Records);
        }

        // CoreFares' own reason for refusing PreBook reaches the agent (live staging, KT 2026-12-21: 422 "Flight no longer available.").
        [Theory]
        [InlineData((HttpStatusCode)422, "{\"message\":\"Flight no longer available.\"}", "CoreFares did not confirm this fare for booking: Flight no longer available. Nothing was booked. Please search again.")]
        [InlineData(HttpStatusCode.BadRequest, "{\"message\":\"bad\"}", "CoreFares did not confirm this fare for booking: bad. Nothing was booked. Please search again.")]
        [InlineData(HttpStatusCode.BadRequest, "not json", CoreFaresBookingService.NoConfirmTokenMessage)]
        public async Task BookSSR_refused_by_CoreFares_shows_its_reason_and_keeps_nothing(HttpStatusCode status, string body, string expected)
        {
            LoggedIn().Enqueue(status, body);

            var answer = Assert.IsType<ApiErrorResponse>(await Provider().BookSSR(Itinerary(), Fare(Facts())));

            Assert.Equal(expected, answer.Error);
            Assert.Empty(_store.Records);
            Assert.Empty(Calls("/Air/ConfirmBook"));
        }

        [Fact]
        public async Task BookSSR_fails_when_the_token_cannot_be_kept()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody());

            var answer = Assert.IsType<ApiErrorResponse>(await Provider(new FakePreBookStore { FailSaves = true }).BookSSR(Itinerary(), Fare(Facts())));

            Assert.Equal(CoreFaresProvider.PreBookNotSavedMessage, answer.Error);
        }

        [Fact]
        public async Task BookSSR_for_a_fare_without_pre_book_sends_nothing()
        {
            var answer = Assert.IsType<ApiOkResponse>(await Provider().BookSSR(Itinerary(Pax(Bag20)), Fare(Facts(isPreBook: false))));

            Assert.Equal(BookingResponseStatus.Successful, Assert.IsType<BookingResponse>(answer.Result).Status);
            Assert.Empty(_handler.Requests);
            Assert.Empty(_store.Records);
        }

        [Fact]
        public async Task BookSSR_refuses_a_fare_of_unknown_type_before_any_call()
        {
            var answer = Assert.IsType<ApiErrorResponse>(await Provider().BookSSR(Itinerary(), Fare(Facts(isLcc: null))));

            Assert.Equal(CoreFaresProvider.PriceAgainMessage, answer.Error);
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task BookSSR_pre_books_an_LCC_fare_too()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody());

            Assert.IsType<ApiOkResponse>(await Provider().BookSSR(Itinerary(), Fare(Facts(isLcc: true))));
            Assert.Single(Calls("/Air/PreBook"));
            Assert.True(_store.Records.ContainsKey(PreBookKey));
        }

        [Fact]
        public async Task BookSSR_for_a_fare_that_was_never_repriced_asks_to_price_again()
        {
            var answer = Assert.IsType<ApiErrorResponse>(await Provider().BookSSR(Itinerary(), Fare("not facts")));

            Assert.Equal(CoreFaresProvider.PriceAgainMessage, answer.Error);
            Assert.Empty(_handler.Requests);
        }

        // ---- Booking with BookSSR's token ----

        [Fact]
        public async Task The_booking_confirms_BookSSRs_pre_book_without_pre_booking_again_and_spends_the_token()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody(token: "tok-ssr"));
            await Provider().BookSSR(Itinerary(Pax(Bag20)), Fare(Facts()));

            // The booking is a later request: a new provider (its own login) over the same token store.
            var bookingCalls = new FakeHttpHandler().Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, BookedBody);
            var answer = Assert.IsType<ApiOkResponse>(await ConfiguredProvider.Over(bookingCalls, preBookStore: _store)
                .Booking(Itinerary(Pax(Bag20)), Facts(), new SessionData()));

            Assert.Equal(BookingResponseStatus.Successful, Assert.IsType<BookingResponse>(answer.Result).Status);
            Assert.DoesNotContain(bookingCalls.Requests, r => r.Uri.EndsWith("/Air/PreBook", StringComparison.Ordinal));
            var confirm = Assert.Single(bookingCalls.Requests, r => r.Uri.EndsWith("/Air/ConfirmBook", StringComparison.Ordinal));
            Assert.Equal("tok-ssr", JsonDocument.Parse(confirm.Body!).RootElement.GetProperty("confirmToken").GetString());
            Assert.Empty(_store.Records); // claimed: a second booking cannot use it
        }

        [Fact]
        public async Task PreBook_of_a_fare_family_sends_its_brand_id_and_a_searched_fare_sends_none()
        {
            // Each provider signs in for itself.
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody()).Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, PreBookBody());

            await Provider().BookSSR(Itinerary(), Fare(Facts(key: Key with { BrandId = 299299 })));
            await Provider().BookSSR(Itinerary(), Fare(Facts()));

            var preBooks = Calls("/Air/PreBook").Select(r => JsonDocument.Parse(r.Body!).RootElement.GetProperty("brandId")).ToList();
            Assert.Equal(299299, preBooks[0].GetInt64());
            Assert.Equal(JsonValueKind.Null, preBooks[1].ValueKind);
        }

        [Fact]
        public async Task A_token_made_for_other_passengers_is_spent_and_the_booking_refused_before_any_call()
        {
            _store.Records[PreBookKey] = new CoreFaresPreBookRecord
            {
                ConfirmToken = "tok-ssr",
                PassengersFingerprint = CoreFaresPassengerFingerprint.Of(new[] { new CoreFaresBookPassenger { FirstName = "Someone", LastName = "Else" } })
            };

            var answer = Assert.IsType<ApiOkResponse>(await Provider().Booking(Itinerary(Pax(Bag20)), Facts(), new SessionData()));

            var response = Assert.IsType<BookingResponse>(answer.Result);
            Assert.Equal((BookingResponseStatus.Failed, CoreFaresProvider.PassengersChangedMessage), (response.Status, response.Error));
            Assert.Empty(_handler.Requests);
            Assert.Empty(_store.Records);
        }

        [Fact]
        public async Task Without_BookSSRs_token_the_booking_is_refused_and_never_pre_books_itself()
        {
            var answer = Assert.IsType<ApiOkResponse>(await Provider().Booking(Itinerary(Pax(Bag20)), Facts(), new SessionData()));

            var response = Assert.IsType<BookingResponse>(answer.Result);
            Assert.Equal((BookingResponseStatus.Failed, CoreFaresBookingService.NoPreBookTokenMessage), (response.Status, response.Error));
            Assert.Empty(_handler.Requests); // no PreBook, no ConfirmBook, not even a login
        }

        [Fact]
        public async Task A_spent_token_cannot_book_twice()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody(token: "tok-ssr")) // each provider signs in for itself
                .Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, BookedBody);
            await Provider().BookSSR(Itinerary(Pax(Bag20)), Fare(Facts()));
            await Provider().Booking(Itinerary(Pax(Bag20)), Facts(), new SessionData());

            var second = Assert.IsType<BookingResponse>(Assert.IsType<ApiOkResponse>(await Provider().Booking(Itinerary(Pax(Bag20)), Facts(), new SessionData())).Result);

            Assert.Equal(CoreFaresBookingService.NoPreBookTokenMessage, second.Error);
            Assert.Single(Calls("/Air/ConfirmBook"));
            Assert.Single(Calls("/Air/PreBook"));
        }

        // ---- Fingerprint ----

        [Fact]
        public void The_fingerprint_ignores_contact_details_but_not_who_travels_or_their_extras()
        {
            CoreFaresBookPassenger Passenger(string first = "Arun", string? email = "a@x.com", string code = Bag20) => new()
            {
                PaxType = "ADT",
                FirstName = first,
                LastName = "Kumar",
                Dob = "1990-05-01",
                Email = email,
                Ancillaries = new List<CoreFaresAncillary> { Extra(code, 861m) }
            };

            string baseline = CoreFaresPassengerFingerprint.Of(new[] { Passenger() });

            Assert.Equal(baseline, CoreFaresPassengerFingerprint.Of(new[] { Passenger(email: "other@x.com") }));
            Assert.NotEqual(baseline, CoreFaresPassengerFingerprint.Of(new[] { Passenger(first: "Ravi") }));
            Assert.NotEqual(baseline, CoreFaresPassengerFingerprint.Of(new[] { Passenger(code: "OB_BAGGAGE_5KG") }));
        }
    }
}
