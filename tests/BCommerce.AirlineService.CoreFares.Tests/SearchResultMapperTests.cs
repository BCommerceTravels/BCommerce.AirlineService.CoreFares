using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;
using BCommerce.Shared.Models;
using Xunit;
using static BCommerce.AirlineService.CoreFares.Tests.TestData;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    public class SearchResultMapperTests
    {
        [Theory]
        [InlineData("SB", "Standard Baggage")]
        [InlineData(" sb ", "Standard Baggage")]
        [InlineData("7 KGs", "7 KGs")]
        [InlineData("SBX", "SBX")]
        [InlineData("", null)]
        [InlineData("   ", null)]
        [InlineData(null, null)]
        public void A_cabin_value_SB_reads_Standard_Baggage_empty_is_none_and_anything_else_is_verbatim(string? raw, string? expected)
            => Assert.Equal(expected, CoreFaresSearchResultMapper.CabinBaggageText(raw));

        private static CoreFaresMappingOutcome Map(SearchRequest request, params CoreFaresFlightOption[] options) =>
            CoreFaresSearchResultMapper.Map(options, new CoreFaresMappingContext(request, "corr-1", "BHD", "USD", Airport));

        [Fact]
        public void Documented_sample_maps_to_a_raw_supplier_currency_result()
        {
            var result = Map(OneWay(), DelBlrOption()).Results.Single();

            Assert.Equal(BookingSource.CoreFares, result.ResultBookingSource);
            Assert.Equal("CoreFares", result.SourceName);
            Assert.Equal("6E", result.ValidatingAirline);
            Assert.True(result.IsLCC);
            Assert.Equal("BHD", result.Currency);
            Assert.Equal(3050.63, result.TotalFare, 2);
            Assert.Equal(2566.86, result.BaseFare, 2);
            Assert.Equal(483.77, result.Tax, 2); // tax + GST

            Assert.Equal("INR", result.Price.SupplierCurrency);
            Assert.Equal(1m, result.Price.RateOfExchange);
            Assert.Equal(3050.63m, Math.Round(result.Price.SupplierPrice, 2));
            Assert.Equal(2566.86m, Math.Round(result.Price.SupBaseFare, 2));
            Assert.Equal(483.77m, Math.Round(result.Price.SupBaseTax, 2));
        }

        [Fact]
        public void Fare_rows_are_per_passenger_type_and_multiplied_by_count()
        {
            var option = DelBlrOption();
            option = new CoreFaresFlightOption
            {
                SearchIdentifier = option.SearchIdentifier,
                FlightOptionId = 1,
                TotalFare = 2 * 110m + 80m + 15m,
                Segments = option.Segments,
                Fares = new List<CoreFaresCalculatedFare>
                {
                    new()
                    {
                        SingleAdtBaseFare = 100m, SingleAdtTax = 8m, SingleAdtGst = 2m, AdtCount = 2,
                        SingleChdBaseFare = 70m, SingleChdTax = 10m, ChdCount = 1,
                        SingleInfBaseFare = 10m, SingleInfTax = 5m, InfCount = 1,
                        BranchCurrency = "INR"
                    }
                }
            };

            var rows = Map(OneWay(adults: 2, children: 1, infants: 1), option).Results.Single().FareBreakdown;

            var adult = rows.Single(r => r.PassengerType == PassengerType.Adult);
            Assert.Equal((2, 200d, 220d, 20d), (adult.PassengerCount, adult.SupBaseFare, adult.SupplierFare, adult.SupplierTax));
            var child = rows.Single(r => r.PassengerType == PassengerType.Child);
            Assert.Equal((1, 70d, 80d), (child.PassengerCount, child.SupBaseFare, child.SupplierFare));
            var infant = rows.Single(r => r.PassengerType == PassengerType.Infant);
            Assert.Equal((1, 10d, 15d), (infant.PassengerCount, infant.SupBaseFare, infant.SupplierFare));
        }

        [Fact]
        public void Option_whose_rows_do_not_add_up_to_total_is_left_out()
        {
            var option = DelBlrOption();
            var mismatched = new CoreFaresFlightOption
            {
                SearchIdentifier = option.SearchIdentifier, FlightOptionId = 9, TotalFare = 9999m, Segments = option.Segments, Fares = option.Fares
            };

            var outcome = Map(OneWay(), mismatched, DelBlrOption());

            Assert.Single(outcome.Results);
            Assert.Contains(outcome.Skipped, s => s.StartsWith("9:"));
        }

        [Fact]
        public void Option_without_fare_currency_or_segments_is_left_out()
        {
            var noSegments = new CoreFaresFlightOption { SearchIdentifier = "s", FlightOptionId = 1, Fares = DelBlrOption().Fares };
            var noFare = new CoreFaresFlightOption { SearchIdentifier = "s", FlightOptionId = 2, Segments = DelBlrOption().Segments };
            var noCurrency = DelBlrOption();
            var noCurrencyContext = new CoreFaresMappingContext(OneWay(), "c", "BHD", null, Airport);
            noCurrency.Fares![0] = new CoreFaresCalculatedFare { SingleAdtBaseFare = 2566.86m, SingleAdtTax = 465.77m, SingleAdtGst = 18m, AdtCount = 1 };

            Assert.Equal(2, Map(OneWay(), noSegments, noFare).Skipped.Count);
            Assert.Empty(CoreFaresSearchResultMapper.Map(new[] { noCurrency }, noCurrencyContext).Results);
        }

        [Fact]
        public void Missing_branch_currency_falls_back_to_supplier_row_currency()
        {
            var option = DelBlrOption();
            option.Fares![0] = new CoreFaresCalculatedFare { SingleAdtBaseFare = 2566.86m, SingleAdtTax = 465.77m, SingleAdtGst = 18m, AdtCount = 1 };

            Assert.Equal("USD", Map(OneWay(), option).Results.Single().Price.SupplierCurrency);
        }

        [Fact]
        public void Segment_fields_baggage_and_flight_number_are_mapped()
        {
            var flight = Map(OneWay(), DelBlrOption()).Results.Single().Flights.Single().Single();

            Assert.Equal("6E", flight.Airline);
            Assert.Equal("2487", flight.FlightNumber);
            Assert.Equal("DEL", flight.Origin.AirportCode);
            Assert.Equal("BLR", flight.Destination.AirportCode);
            Assert.Equal(TimeSpan.FromMinutes(175), flight.Duration);
            Assert.Equal(("R", "Y", "321"), (flight.BookingClass, flight.CabinClass, flight.Craft));
            Assert.Equal("15 KGs", flight.DefaultBaggage);
            Assert.Equal("7 KGs", flight.CarryOnBaggage);
            Assert.Equal((0, 0, 0, false), (flight.Group, flight.SegmentId, flight.Stops, flight.StopOver));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Missing_cabin_baggage_shows_the_airline_policy(string? cabinBaggage)
        {
            var option = DelBlrOption();
            option.Baggage![0] = new CoreFaresBaggage { PaxType = "ADT", CityPair = "DELBLR", BaggageInfo = "15 KGs", CabinBaggageInfo = cabinBaggage };

            var flight = Map(OneWay(), option).Results.Single().Flights.Single().Single();

            Assert.Equal(("15 KGs", "As Per Airline Policy"), (flight.DefaultBaggage, flight.CarryOnBaggage));
        }

        [Fact]
        public void No_baggage_row_for_the_segment_shows_the_airline_policy_for_cabin_baggage()
        {
            var option = DelBlrOption();
            option.Baggage!.Clear();

            Assert.Equal("As Per Airline Policy", Map(OneWay(), option).Results.Single().Flights.Single().Single().CarryOnBaggage);
        }

        [Fact]
        public void Return_option_is_split_into_outbound_and_return_groups()
        {
            var option = DelBlrOption(Seg("DEL", "BOM"), Seg("BOM", "BLR"), Seg("BLR", "DEL", "6E100", isReturn: true));

            var result = Map(Return(), option).Results.Single();

            Assert.Equal(2, result.Flights.Length);
            Assert.Equal(new[] { "DEL", "BOM" }, result.Flights[0].Select(f => f.Origin.AirportCode));
            Assert.True(result.Flights[0][0].StopOver);
            Assert.Equal(1, result.Flights[0][1].SegmentId);
            Assert.Equal(1, result.Flights[0][0].Stops);
            Assert.Equal(1, result.Flights[1].Single().Group);
            Assert.Equal("100", result.Flights[1].Single().FlightNumber);
        }

        [Fact]
        public void Each_segment_is_keyed_by_its_1_based_position_in_the_CoreFares_segment_list()
        {
            // The return segment is listed FIRST by CoreFares: the key follows CoreFares' list (Validate's segmentIndex), not the group.
            var option = DelBlrOption(Seg("BLR", "DEL", "6E100", isReturn: true), Seg("DEL", "BOM"), Seg("BOM", "BLR"));

            var result = Map(Return(), option).Results.Single();

            Assert.Equal(new[] { "2", "3" }, result.Flights[0].Select(f => f.FareInfoKey));
            Assert.Equal("1", result.Flights[1].Single().FareInfoKey);
        }

        [Fact]
        public void MultiCity_option_is_split_by_requested_destinations()
        {
            // Documented sample: DXB-MCT was answered as DXB-CAI + CAI-MCT.
            var option = DelBlrOption(Seg("JFK", "LHR", "VS 26", "VS"), Seg("LGW", "DXB", "EK10", "EK"), Seg("DXB", "CAI", "MS902", "MS"), Seg("CAI", "MCT", "MS930", "MS"));

            var result = Map(MultiCity(("JFK", "LHR"), ("LGW", "DXB"), ("DXB", "MCT")), option).Results.Single();

            Assert.Equal(new[] { 1, 1, 2 }, result.Flights.Select(g => g.Length));
            Assert.Equal("26", result.Flights[0][0].FlightNumber);
            Assert.Equal(new[] { 2, 2 }, result.Flights[2].Select(f => f.Group));
        }

        [Fact]
        public void MultiCity_legs_ignore_isReturn_which_CoreFares_does_not_use_as_a_leg_marker()
        {
            // Staging 2026-12-15: legs 2+ came back isReturn=true (or every segment false).
            var option = DelBlrOption(Seg("DXB", "BOM"), Seg("BOM", "DEL", isReturn: true), Seg("DEL", "DXB", isReturn: true));

            var result = Map(MultiCity(("DXB", "BOM"), ("BOM", "DEL"), ("DEL", "DXB")), option).Results.Single();

            Assert.Equal(new[] { "DXB-BOM", "BOM-DEL", "DEL-DXB" }, result.Flights.Select(g => g[0].Origin.AirportCode + "-" + g[^1].Destination.AirportCode));
        }

        [Fact]
        public void MultiCity_leg_ends_at_another_airport_of_the_requested_city()
        {
            // Searched BOM; CoreFares landed leg 1 at NMI (Navi Mumbai) and flew leg 2 from there.
            Airport Cities(string? code) => new() { AirportCode = code, CityCode = code == "NMI" ? "BOM" : code };
            var option = DelBlrOption(Seg("DXB", "NMI"), Seg("NMI", "DEL", isReturn: true), Seg("DEL", "DXB", isReturn: true));

            var outcome = CoreFaresSearchResultMapper.Map(new[] { option },
                new CoreFaresMappingContext(MultiCity(("DXB", "BOM"), ("BOM", "DEL"), ("DEL", "DXB")), "corr-1", "BHD", "USD", Cities));

            Assert.Equal(new[] { 1, 1, 1 }, outcome.Results.Single().Flights.Select(g => g.Length));
        }

        [Fact]
        public void MultiCity_leg_searched_by_city_code_ends_at_one_of_its_airports()
        {
            Airport Cities(string? code) => new() { AirportCode = code, CityCode = code is "LHR" or "LGW" ? "LON" : code };
            var option = DelBlrOption(Seg("DXB", "LHR", "EK1", "EK"), Seg("LGW", "JFK", "VS3", "VS"));

            var outcome = CoreFaresSearchResultMapper.Map(new[] { option },
                new CoreFaresMappingContext(MultiCity(("DXB", "LON"), ("LON", "NYC")), "corr-1", "BHD", "USD", Cities));

            Assert.Empty(outcome.Skipped);
            Assert.Equal(new[] { "EK", "VS" }, outcome.Results.Single().Flights.Select(g => g[0].Airline));
        }

        [Fact]
        public void MultiCity_option_whose_legs_cannot_be_matched_is_left_out_never_shown_with_wrong_legs()
        {
            var option = DelBlrOption(Seg("DXB", "BAH"), Seg("BAH", "DEL"), Seg("DEL", "DXB"));

            var outcome = Map(MultiCity(("DXB", "BOM"), ("BOM", "DEL"), ("DEL", "DXB")), option);

            Assert.Empty(outcome.Results);
            Assert.Contains("multi-city legs", Assert.Single(outcome.Skipped));
        }

        [Fact]
        public void Direct_only_search_drops_options_with_a_connection()
        {
            var request = OneWay();
            request.MaxStops = "0";
            var connecting = DelBlrOption(Seg("DEL", "BOM"), Seg("BOM", "BLR"));

            var outcome = Map(request, connecting, DelBlrOption());

            Assert.Single(outcome.Results);
            Assert.Single(outcome.Skipped);
        }

        [Fact]
        public void Journey_key_carries_the_handles_later_calls_need()
        {
            var result = Map(OneWay(), DelBlrOption()).Results.Single();

            Assert.True(CoreFaresJourneyKey.TryParse(result.JourneySellKey, out var key));
            Assert.Equal(("cb4ae8ad-a2e1-4f62-80f5-cd7f951023a4", 3536L, "corr-1"), (key!.SearchIdentifier, key.FlightOptionId, key.CorrelationId));
            Assert.Equal("3536", result.SolutionId);
            Assert.Equal(key.SearchIdentifier, result.SolutionKey);
        }

        [Theory]
        [InlineData("6E2487", "6E", "2487")]
        [InlineData("VS 26", "VS", "26")]
        [InlineData("2487", "6E", "2487")]
        [InlineData("6E", "6E", "6E")]
        [InlineData(null, "6E", "")]
        public void Carrier_prefix_is_stripped_from_flight_number(string? number, string carrier, string expected)
        {
            Assert.Equal(expected, CoreFaresSearchResultMapper.StripCarrierPrefix(number, carrier));
        }
    }
}
