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
    /// <summary>
    /// A PreBook price change (design doc §7j): BookSSR keeps PreBook's new fare total and answers PriceChanged; the Airline API then
    /// has it spread equally over every passenger's base fare on the session fare (no new supplier call) and prices it again.
    /// </summary>
    public class PreBookPriceChangeTests
    {
        private const string SearchId = "f331ba65-eed9-430c-acd3-c855e8756259";
        private const long OptionId = 1;
        private const string Correlation = "search-corr-9";
        private const decimal FareTotal = 341.71m;
        private const string Bag20 = "OB_BAGGAGE_20KG";

        private readonly FakeHttpHandler _handler = new();
        private readonly FakePreBookStore _store = new();

        private static CoreFaresJourneyKey Key => new(SearchId, OptionId, Correlation);

        private static string TokenKey => $"CoreFaresPreBook:session-1:{SearchId}:{OptionId}";

        private static string PriceChangeKey => $"CoreFaresPreBookPriceChange:session-1:{SearchId}:{OptionId}";

        private CoreFaresProvider Provider(ICoreFaresPreBookStore? store = null) => ConfiguredProvider.Over(_handler, preBookStore: store ?? _store);

        private FakeHttpHandler LoggedIn() => _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk);

        private static string Facts() => JsonSerializer.Serialize(new CoreFaresValidationFacts
        {
            JourneyKey = Key.Format(),
            IsPreBook = true,
            IsLcc = false,
            TotalFare = FareTotal,
            Ancillaries = new List<CoreFaresAncillary> { new() { ProductCode = Bag20, ProductName = "OutBoundBaggage", Price = 861m, SegmentIndex = -1 } }
        }, CoreFaresApiClient.JsonOptions);

        private static FlightPassenger Pax(string? bags = null) => new()
        {
            Title = "Mr",
            FirstName = "Arun",
            LastName = "Kumar",
            Gender = Gender.Male,
            Type = PassengerType.Adult,
            DateOfBirth = new DateTime(1990, 5, 1),
            Nationality = new Country { CountryCode = "IN" },
            Email = "arun@example.com",
            CellPhone = "9876543210",
            IsLeadPax = true,
            BaggageCode = bags,
            BaggageType = bags
        };

        private static FlightItinerary Itinerary(string? bags = null) => new() { Passenger = new[] { Pax(bags) } };

        private static SearchResult Fare() => new() { TransactionIdentifier = Facts(), FlightGuId = "guid-1" };

        private static string PreBookBody(decimal updatedTotal, bool isPriceChange = false) =>
            "{\"statusCode\":200,\"result\":{\"confirmToken\":\"tok-1\",\"updatedTotalFare\":" + updatedTotal.ToString(CultureInfo.InvariantCulture) +
            ",\"isPriceChange\":" + (isPriceChange ? "true" : "false") + "}}";

        // ---- BookSSR ----

        [Fact]
        public async Task A_new_price_without_extras_is_answered_as_PriceChanged_and_kept_for_the_reprice()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody(351.71m, isPriceChange: true));
            var itinerary = Itinerary();

            var answer = Assert.IsType<ApiOkResponse>(await Provider().BookSSR(itinerary, Fare()));

            var response = Assert.IsType<BookingResponse>(answer.Result);
            Assert.Equal(BookingResponseStatus.PriceChanged, response.Status);
            Assert.Equal(CoreFaresProvider.PreBookPriceChangedMessage, response.Error);
            Assert.Same(itinerary, response.FlightItinerary);
            Assert.Equal(351.71m, _store.Records[PriceChangeKey].NewFareTotal);
            Assert.False(_store.Records.ContainsKey(TokenKey)); // no token: ConfirmBook can't follow this PreBook
        }

        /// <summary>PreBook's answer as live staging sends it (2026-12-21): the total under "totalFare", extras included.</summary>
        private static string LiveBody(decimal totalFare, bool isPriceChange) =>
            "{\"statusCode\":200,\"message\":\"POST Request successful.\",\"result\":{\"confirmToken\":\"tok-1\",\"totalFare\":" +
            totalFare.ToString(CultureInfo.InvariantCulture) + ",\"isPriceChange\":" + (isPriceChange ? "true" : "false") + "}}";

        [Fact]
        public async Task A_new_price_with_extras_keeps_the_total_less_the_extras_because_PreBook_includes_them()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, LiveBody(1202.74m, isPriceChange: true)); // 341.71 + 861 extras + 0.03

            var answer = Assert.IsType<ApiOkResponse>(await Provider().BookSSR(Itinerary(Bag20), Fare()));

            Assert.Equal(BookingResponseStatus.PriceChanged, Assert.IsType<BookingResponse>(answer.Result).Status);
            Assert.Equal(341.74m, _store.Records[PriceChangeKey].NewFareTotal); // the extras keep their own price
            Assert.False(_store.Records.ContainsKey(TokenKey));
        }

        [Fact]
        public async Task The_live_totalFare_field_is_read_as_PreBooks_total()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, LiveBody(351.71m, isPriceChange: true));

            Assert.IsType<ApiOkResponse>(await Provider().BookSSR(Itinerary(), Fare()));

            Assert.Equal(351.71m, _store.Records[PriceChangeKey].NewFareTotal);
        }

        [Theory]
        [InlineData(1202.71)] // fare + extras: the live shape
        [InlineData(341.71)] // fare alone
        public async Task IsPriceChange_with_a_total_that_matches_our_fare_is_not_a_price_change(double total)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, LiveBody((decimal)total, isPriceChange: true));

            var answer = Assert.IsType<ApiOkResponse>(await Provider().BookSSR(Itinerary(Bag20), Fare()));

            Assert.Equal(BookingResponseStatus.Successful, Assert.IsType<BookingResponse>(answer.Result).Status);
            Assert.Equal("tok-1", _store.Records[TokenKey].ConfirmToken);
            Assert.False(_store.Records.ContainsKey(PriceChangeKey));
        }

        [Fact]
        public async Task A_total_not_above_the_extras_is_refused()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, LiveBody(800m, isPriceChange: true)); // extras alone are 861

            var answer = Assert.IsType<ApiErrorResponse>(await Provider().BookSSR(Itinerary(Bag20), Fare()));

            Assert.Equal(CoreFaresProvider.PreBookPriceChangedMessage, answer.Error);
            Assert.Empty(_store.Records);
        }

        [Fact]
        public async Task A_price_change_that_cannot_be_stored_is_refused()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody(351.71m, isPriceChange: true));

            var answer = Assert.IsType<ApiErrorResponse>(await Provider(new FakePreBookStore { FailSaves = true }).BookSSR(Itinerary(), Fare()));

            Assert.Equal(CoreFaresProvider.PreBookPriceChangedMessage, answer.Error);
        }

        [Fact]
        public async Task The_same_price_still_keeps_the_token_and_no_price_change()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody(FareTotal));

            var answer = Assert.IsType<ApiOkResponse>(await Provider().BookSSR(Itinerary(), Fare()));

            Assert.Equal(BookingResponseStatus.Successful, Assert.IsType<BookingResponse>(answer.Result).Status);
            Assert.Equal("tok-1", _store.Records[TokenKey].ConfirmToken);
            Assert.False(_store.Records.ContainsKey(PriceChangeKey));
        }

        // ---- Applying it to the session fare (no supplier call) ----

        /// <summary>
        /// The session fare as the Airline API holds it after reprice: rows already converted to BHD, with the supplier (AED) stamps
        /// 2 adults at 100 + 20 tax and 1 child at 80 + 15 tax = 335.00 AED, and Validate's facts saying 335.00.
        /// </summary>
        private static SearchResult SessionFare() => new()
        {
            FlightGuId = "guid-1",
            Currency = "BHD",
            TransactionIdentifier = JsonSerializer.Serialize(new CoreFaresValidationFacts
            {
                JourneyKey = Key.Format(), IsPreBook = true, IsLcc = false, TotalFare = 335.00m, BrandName = "VALUE",
                Ancillaries = new List<CoreFaresAncillary> { new() { ProductCode = Bag20, ProductName = "OutBoundBaggage", Price = 861m, SegmentIndex = -1 } }
            }, CoreFaresApiClient.JsonOptions),
            FareBreakdown = new[]
            {
                new Fare { PassengerType = PassengerType.Adult, PassengerCount = 2, BaseFare = 20.5, TotalFare = 24.6, SupBaseFare = 200, SupplierFare = 240, SupplierTax = 40 },
                new Fare { PassengerType = PassengerType.Child, PassengerCount = 1, BaseFare = 8.2, TotalFare = 9.73, SupBaseFare = 80, SupplierFare = 95, SupplierTax = 15 },
            },
            TotalFare = 34.33,
            Price = new PriceAccounts { SupplierCurrency = "AED", SupplierPrice = 335.00m, SupBaseFare = 280.00m, SupBaseTax = 55.00m }
        };

        [Fact]
        public async Task A_kept_price_change_is_spread_over_every_passengers_supplier_base_fare()
        {
            _store.Records[PriceChangeKey] = new CoreFaresPreBookRecord { NewFareTotal = 365.00m }; // +30 over 3 passengers = 10 each
            var fare = SessionFare();

            Assert.True(await Provider().ApplyPreBookPriceChangeAsync(fare));

            var adult = fare.FareBreakdown[0];
            var child = fare.FareBreakdown[1];
            Assert.Equal((220.0, 260.0, 40.0), (adult.SupBaseFare, adult.SupplierFare, adult.SupplierTax)); // 2 × (100 + 10); tax unchanged
            Assert.Equal((90.0, 105.0, 15.0), (child.SupBaseFare, child.SupplierFare, child.SupplierTax));
            Assert.Equal((365.00m, 310.00m, 55.00m), (fare.Price.SupplierPrice, fare.Price.SupBaseFare, fare.Price.SupBaseTax));
            Assert.Equal((20.5, 34.33), (adult.BaseFare, fare.TotalFare)); // agency amounts: rewritten by the API's pricing, not here
            var facts = CoreFaresValidationFacts.TryRead(fare.TransactionIdentifier)!;
            Assert.Equal((365.00m, "VALUE"), (facts.TotalFare, facts.BrandName)); // the next PreBook is compared with the new total
            Assert.Empty(_store.Records); // used once
            Assert.Empty(_handler.Requests); // no call to CoreFares
        }

        [Fact]
        public async Task Without_a_kept_price_change_the_fare_is_unchanged()
        {
            var fare = SessionFare();

            Assert.False(await Provider().ApplyPreBookPriceChangeAsync(fare));

            Assert.Equal(200.0, fare.FareBreakdown[0].SupBaseFare);
            Assert.Equal(335.00m, CoreFaresValidationFacts.TryRead(fare.TransactionIdentifier)!.TotalFare);
        }

        [Fact]
        public async Task A_price_change_that_would_make_a_base_fare_negative_is_not_applied()
        {
            _store.Records[PriceChangeKey] = new CoreFaresPreBookRecord { NewFareTotal = 35.00m }; // -300 over 3 = -100 each; child base 80
            var fare = SessionFare();

            Assert.False(await Provider().ApplyPreBookPriceChangeAsync(fare));

            Assert.Equal((200.0, 80.0), (fare.FareBreakdown[0].SupBaseFare, fare.FareBreakdown[1].SupBaseFare));
            Assert.Equal(335.00m, CoreFaresValidationFacts.TryRead(fare.TransactionIdentifier)!.TotalFare);
        }

        [Fact]
        public async Task BookSSR_then_apply_then_BookSSR_again_keeps_the_token_for_the_new_price()
        {
            var fare = SessionFare();
            var itinerary = Itinerary();
            LoggedIn().Enqueue(HttpStatusCode.OK, PreBookBody(365.00m, isPriceChange: true)).Enqueue(HttpStatusCode.OK, PreBookBody(365.00m));
            var provider = Provider();

            var first = Assert.IsType<BookingResponse>(Assert.IsType<ApiOkResponse>(await provider.BookSSR(itinerary, fare)).Result);
            Assert.True(await provider.ApplyPreBookPriceChangeAsync(fare));
            var second = Assert.IsType<BookingResponse>(Assert.IsType<ApiOkResponse>(await provider.BookSSR(itinerary, fare)).Result);

            Assert.Equal((BookingResponseStatus.PriceChanged, BookingResponseStatus.Successful), (first.Status, second.Status));
            Assert.Equal("tok-1", _store.Records[TokenKey].ConfirmToken);
        }

        /// <summary>
        /// The live case (KT, 2026-12-21): baggage chosen, PreBook answers totalFare = fare + extras + 0.03 with isPriceChange, and
        /// the second PreBook still says isPriceChange; its total matches the new fare + extras, so the token is kept.
        /// </summary>
        [Fact]
        public async Task With_extras_the_second_PreBook_still_flagged_keeps_the_token_when_its_total_matches()
        {
            var fare = SessionFare(); // 335.00 AED
            var itinerary = Itinerary(Bag20); // + 861 extras
            LoggedIn().Enqueue(HttpStatusCode.OK, LiveBody(1196.03m, isPriceChange: true)).Enqueue(HttpStatusCode.OK, LiveBody(1196.03m, isPriceChange: true));
            var provider = Provider();

            var first = Assert.IsType<BookingResponse>(Assert.IsType<ApiOkResponse>(await provider.BookSSR(itinerary, fare)).Result);
            Assert.True(await provider.ApplyPreBookPriceChangeAsync(fare));
            var second = Assert.IsType<BookingResponse>(Assert.IsType<ApiOkResponse>(await provider.BookSSR(itinerary, fare)).Result);

            Assert.Equal((BookingResponseStatus.PriceChanged, BookingResponseStatus.Successful), (first.Status, second.Status));
            Assert.Equal(335.03m, fare.Price.SupplierPrice); // only the 0.03 went into the base fares
            Assert.Equal("tok-1", _store.Records[TokenKey].ConfirmToken);
        }

        // ---- The spread ----

        private static SearchResult Rows(params (PassengerType Type, int Count, double Base, double Tax)[] rows)
        {
            var fares = rows.Select(r => new Fare
            {
                PassengerType = r.Type,
                PassengerCount = r.Count,
                SupBaseFare = r.Base * r.Count,
                SupplierFare = (r.Base + r.Tax) * r.Count,
                SupplierTax = r.Tax * r.Count
            }).ToArray();
            decimal total = (decimal)fares.Sum(f => f.SupplierFare);
            return new SearchResult
            {
                FareBreakdown = fares,
                Price = new PriceAccounts { SupplierPrice = total, SupBaseFare = (decimal)fares.Sum(f => f.SupBaseFare) }
            };
        }

        [Fact]
        public void Ten_over_two_passengers_adds_five_to_each_base_fare()
        {
            var fare = Rows((PassengerType.Adult, 2, 100, 20));

            Assert.True(CoreFaresPriceChangeSpread.TryApply(fare, 240m, 250m, out _));

            Assert.Equal((210.0, 250.0, 250.00m), (fare.FareBreakdown[0].SupBaseFare, fare.FareBreakdown[0].SupplierFare, fare.Price.SupplierPrice));
        }

        [Fact]
        public void A_difference_that_does_not_split_evenly_puts_the_leftover_on_the_first_row_and_adds_up_exactly()
        {
            var fare = Rows((PassengerType.Adult, 2, 100, 20), (PassengerType.Infant, 1, 10, 5)); // 255.00

            Assert.True(CoreFaresPriceChangeSpread.TryApply(fare, 255.00m, 265.00m, out _)); // +10 over 3 → 3.33 each, 0.01 left over

            Assert.Equal(206.67, fare.FareBreakdown[0].SupBaseFare, 2);
            Assert.Equal(13.33, fare.FareBreakdown[1].SupBaseFare, 2);
            Assert.Equal(265.00m, Math.Round((decimal)fare.FareBreakdown.Sum(f => f.SupplierFare), 2));
            Assert.Equal(265.00m, fare.Price.SupplierPrice);
        }

        [Fact]
        public void A_lower_price_is_taken_off_every_base_fare()
        {
            var fare = Rows((PassengerType.Adult, 1, 100, 20), (PassengerType.Child, 1, 80, 15)); // 215.00

            Assert.True(CoreFaresPriceChangeSpread.TryApply(fare, 215.00m, 205.00m, out _));

            Assert.Equal((95.0, 75.0), (fare.FareBreakdown[0].SupBaseFare, fare.FareBreakdown[1].SupBaseFare));
            Assert.Equal((20.0, 15.0), (fare.FareBreakdown[0].SupplierTax, fare.FareBreakdown[1].SupplierTax));
        }

        [Fact]
        public void A_fare_without_passenger_rows_is_not_changed()
        {
            var fare = new SearchResult { FareBreakdown = Array.Empty<Fare>() };

            Assert.False(CoreFaresPriceChangeSpread.TryApply(fare, 100m, 110m, out var reason));
            Assert.NotEmpty(reason);
        }
    }
}
