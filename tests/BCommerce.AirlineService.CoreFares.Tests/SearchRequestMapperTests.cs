using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.Shared;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    public class SearchRequestMapperTests
    {
        [Fact]
        public void OneWay_maps_route_date_pax_and_cabin()
        {
            var request = TestData.OneWay("del", "blr", adults: 2, children: 1, infants: 1);

            var mapped = CoreFaresSearchRequestMapper.Map(request)!;

            Assert.Equal("OneWay", mapped.AirTravelType);
            Assert.False(mapped.IsMultiDestination);
            Assert.Equal("DEL", mapped.Origin);
            Assert.Equal("BLR", mapped.Destination);
            Assert.Equal("2026-04-15", mapped.DepartureDateTime);
            Assert.Null(mapped.ReturnDateTime);
            Assert.Null(mapped.MultiCitySegments);
            Assert.Equal((2, 1, 1), (mapped.AdultCount, mapped.ChildCount, mapped.InfantCount));
            Assert.Equal("Economy", mapped.CabinClass);
        }

        [Fact]
        public void Return_sets_round_trip_and_return_date()
        {
            var mapped = CoreFaresSearchRequestMapper.Map(TestData.Return())!;

            Assert.Equal("RoundTrip", mapped.AirTravelType);
            Assert.Equal("2026-04-15", mapped.DepartureDateTime);
            Assert.Equal("2026-04-20", mapped.ReturnDateTime);
            Assert.False(mapped.IsMultiDestination);
        }

        [Fact]
        public void Two_segments_that_do_not_fly_back_are_multi_city()
        {
            var request = TestData.MultiCity(("DEL", "BLR"), ("BOM", "DXB"));
            request.Type = SearchType.Return; // even when the UI calls it a return

            var mapped = CoreFaresSearchRequestMapper.Map(request)!;

            Assert.Equal("MultiCity", mapped.AirTravelType);
        }

        [Fact]
        public void MultiCity_sends_every_leg_and_no_top_level_route()
        {
            var mapped = CoreFaresSearchRequestMapper.Map(TestData.MultiCity(("JFK", "LHR"), ("LGW", "DXB"), ("DXB", "MCT")))!;

            Assert.Equal("MultiCity", mapped.AirTravelType);
            Assert.True(mapped.IsMultiDestination);
            Assert.Null(mapped.Origin);
            Assert.Null(mapped.DepartureDateTime);
            Assert.Equal(new[] { "JFK-LHR-2026-04-15", "LGW-DXB-2026-04-20", "DXB-MCT-2026-04-25" },
                mapped.MultiCitySegments!.Select(s => $"{s.Origin}-{s.Destination}-{s.DepartureDate}"));
        }

        [Theory]
        [InlineData(CabinClass.Economy, "Economy")]
        [InlineData(CabinClass.PremiumEconomy, "PremiumEconomy")]
        [InlineData(CabinClass.Business, "Business")]
        [InlineData(CabinClass.PremiumBusiness, "Business")]
        [InlineData(CabinClass.First, "First")]
        [InlineData(CabinClass.All, "Economy")]
        [InlineData(CabinClass.NoCabin, "Economy")]
        public void Cabin_is_mapped_to_supplier_names(CabinClass cabin, string expected)
        {
            Assert.Equal(expected, CoreFaresSearchRequestMapper.MapCabin(cabin));
        }

        [Fact]
        public void Preferred_airlines_become_a_distinct_include_list()
        {
            var request = TestData.Return();
            request.Segments[0].PreferredAirlines = new[] { "ek", "QR" };
            request.Segments[1].PreferredAirlines = new[] { "EK", " " };

            var mapped = CoreFaresSearchRequestMapper.Map(request)!;

            Assert.Equal("EK,QR", mapped.IncludeCarrier);
            Assert.Equal(string.Empty, mapped.ExcludeCarrier);
        }

        [Fact]
        public void Adult_count_is_at_least_one_and_negative_counts_are_zero()
        {
            var mapped = CoreFaresSearchRequestMapper.Map(TestData.OneWay(adults: 0, children: -1, infants: -2))!;

            Assert.Equal((1, 0, 0), (mapped.AdultCount, mapped.ChildCount, mapped.InfantCount));
        }

        [Fact]
        public void Request_without_segments_is_not_sent()
        {
            Assert.Null(CoreFaresSearchRequestMapper.Map(new SearchRequest { Segments = Array.Empty<FlightSegment>() }));
            Assert.Null(CoreFaresSearchRequestMapper.Map(new SearchRequest()));
        }
    }
}
