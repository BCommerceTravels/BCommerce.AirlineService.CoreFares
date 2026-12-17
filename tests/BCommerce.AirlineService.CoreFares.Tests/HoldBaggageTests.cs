using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared;
using BCommerce.Shared.Models;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>
    /// A held (or still-confirming) booking stores the baggage GetBooking booked (design doc §7c, owner 2026-12-17): Queue Ticket
    /// saves no baggage rows of its own, so these rows are what the e-ticket shows (QGKTSZ had none).
    /// </summary>
    public class HoldBaggageTests
    {
        private static FlightPassenger Pax(int paxId, PassengerType type = PassengerType.Adult, string? cabin = null) =>
            new() { PaxId = paxId, FirstName = "A" + paxId, LastName = "TEST", Type = type, CabinBaggage = cabin! };

        /// <summary>DEL-JAI-BLR, as QGKTSZ (two flights, one journey).</summary>
        private static FlightItinerary DelJaiBlr(params FlightPassenger[] passengers) => new()
        {
            Passenger = passengers,
            Segments = new[]
            {
                new FlightInfo { Group = 0, SegmentId = 0, Origin = new Airport { AirportCode = "DEL" }, Destination = new Airport { AirportCode = "JAI" },
                    DefaultBaggage = "SEARCH", CarryOnBaggage = "SEARCH" },
                new FlightInfo { Group = 0, SegmentId = 1, Origin = new Airport { AirportCode = "JAI" }, Destination = new Airport { AirportCode = "BLR" },
                    DefaultBaggage = "SEARCH", CarryOnBaggage = "SEARCH" }
            }
        };

        /// <summary>A GetBooking answer with the given status and <c>airBaggageDetails</c> rows (paxType, cityPair, checked, cabin).</summary>
        private static CoreFaresBooking GetBooking(string status, params (string Pax, string Pair, string Checked, string Cabin)[] rows)
        {
            string baggage = string.Join(",", rows.Select(r =>
                "{\"paxType\":\"" + r.Pax + "\",\"cityPair\":\"" + r.Pair + "\",\"baggageInfo\":\"" + r.Checked + "\",\"cabinBaggageInfo\":\"" + r.Cabin + "\"}"));
            string body = "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[{\"bookingId\":70018,\"referenceNumber\":\"CFR122670018\",\"paxId\":1,\"firstName\":\"A\",\"lastName\":\"TEST\",\"paxType\":\"ADT\",\"tickets\":[]}]," +
                "\"clientflightDetails\":[{\"status\":\"" + status + "\",\"pnr\":\"QGKTSZ\",\"isLCC\":false,\"isPriceChange\":false,\"airBaggageDetails\":[" + baggage + "]}]}}";
            return CoreFaresBookingService.ReadBooking(body)!;
        }

        private static readonly (string, string, string, string)[] QgktszBaggage =
        {
            ("ADT", "DELJAI", "25KG", "1PC/7KG"),
            ("ADT", "JAIBLR", "25KG", "7KG")
        };

        [Fact]
        public void A_hold_stores_GetBooking_s_checked_bag_per_passenger_per_flight_never_search_s()
        {
            var itinerary = DelJaiBlr(Pax(1), Pax(2));

            var rows = CoreFaresBookingMapper.Held(itinerary, GetBooking("Booked", QgktszBaggage)).PtcDetail;

            Assert.Equal(new[]
            {
                (0, "DEL", "JAI", "25KG", "ADT"), (1, "JAI", "BLR", "25KG", "ADT"),
                (0, "DEL", "JAI", "25KG", "ADT"), (1, "JAI", "BLR", "25KG", "ADT")
            }, rows.Select(r => (r.SegmentId, r.NVA, r.NVB, r.Baggage, r.PaxType)));
            Assert.DoesNotContain(rows, r => r.Baggage == "SEARCH");
        }

        [Fact]
        public void A_hold_sets_each_passenger_s_hand_bag_from_GetBooking()
        {
            var itinerary = DelJaiBlr(Pax(1, cabin: "1PC/7KGKg, 7KGKg"), Pax(2));

            CoreFaresBookingMapper.Held(itinerary, GetBooking("Booked", QgktszBaggage));

            Assert.All(itinerary.Passenger, p => Assert.Equal("1PC/7KG,7KG", p.CabinBaggage));
        }

        [Fact]
        public void A_flight_GetBooking_names_no_hand_bag_for_keeps_the_passenger_page_entry()
        {
            var itinerary = DelJaiBlr(Pax(1, cabin: "7 Kg,8 Kg"));

            CoreFaresBookingMapper.Held(itinerary, GetBooking("Booked", ("ADT", "DELJAI", "25KG", "1PC/7KG"), ("ADT", "JAIBLR", "25KG", "")));

            Assert.Equal("1PC/7KG,8 Kg", itinerary.Passenger[0].CabinBaggage);
        }

        [Fact]
        public void A_hand_bag_booked_as_SB_is_stored_and_shown_as_Standard_Baggage()
        {
            var itinerary = DelJaiBlr(Pax(1, cabin: "7 Kg,8 Kg"));

            var rows = CoreFaresBookingMapper.Held(itinerary, GetBooking("Booked", ("ADT", "DELJAI", "25KG", "SB"), ("ADT", "JAIBLR", "25KG", "7KG"))).PtcDetail;

            Assert.Equal(new[] { "Standard Baggage", "7KG" }, rows.Select(r => r.CarryOnBaggage));
            Assert.Equal("Standard Baggage,7KG", itinerary.Passenger[0].CabinBaggage);
        }

        [Fact]
        public void No_baggage_booked_stores_no_checked_bag_the_airline_policy_hand_bag_and_leaves_the_passenger_page_hand_bag_unchanged()
        {
            var itinerary = DelJaiBlr(Pax(1, cabin: "10 Kg"));

            var rows = CoreFaresBookingMapper.Held(itinerary, GetBooking("Booked")).PtcDetail;

            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.Equal(("", "As Per Airline Policy"), (r.Baggage, r.CarryOnBaggage)));
            Assert.Equal("10 Kg", itinerary.Passenger[0].CabinBaggage);
        }

        [Fact]
        public void A_child_takes_the_child_row_and_the_adult_the_adult_row()
        {
            var itinerary = DelJaiBlr(Pax(1), Pax(2, PassengerType.Child));

            var rows = CoreFaresBookingMapper.Held(itinerary, GetBooking("Booked",
                ("ADT", "DELJAI", "25KG", "7KG"), ("CHD", "DELJAI", "15KG", "7KG"))).PtcDetail;

            Assert.Equal(new[] { ("ADT", "25KG"), ("ADT", ""), ("CHD", "15KG"), ("CHD", "") }, rows.Select(r => (r.PaxType, r.Baggage)));
        }

        [Fact]
        public void A_still_confirming_hold_stores_the_same_rows()
        {
            var itinerary = DelJaiBlr(Pax(1));

            var answer = CoreFaresBookingMapper.Pending(itinerary, GetBooking("BookingInProcess", QgktszBaggage));

            Assert.Equal(new[] { "25KG", "25KG" }, answer.PtcDetail.Select(r => r.Baggage));
            Assert.Equal("1PC/7KG,7KG", itinerary.Passenger[0].CabinBaggage);
        }

        // ---- paid (extra) baggage: flightPassengerList[].extraBaggage, one entry per flight (CCU-IXB-BOM sample, 2026-12-17) ----

        /// <summary>A GetBooking answer whose passengers carry <c>extraBaggage</c> (null = the field is absent).</summary>
        private static CoreFaresBooking WithExtras(string status, params (string First, string Last, string Type, string? Extras)[] pax)
        {
            string passengers = string.Join(",", pax.Select((p, i) =>
                "{\"bookingId\":70013,\"referenceNumber\":\"CFR122670013\",\"paxId\":" + (253069 + i) + ",\"firstName\":\"" + p.First + "\",\"lastName\":\"" + p.Last +
                "\",\"paxType\":\"" + p.Type + "\",\"tickets\":[]" + (p.Extras == null ? "" : ",\"extraBaggage\":[" + p.Extras + "]") + "}"));
            string body = "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[" + passengers + "]," +
                "\"clientflightDetails\":[{\"status\":\"" + status + "\",\"pnr\":\"\",\"isLCC\":true,\"isPriceChange\":false}]}}";
            return CoreFaresBookingService.ReadBooking(body)!;
        }

        private static string Extra(decimal quantity, string unit = "KG", decimal price = 72.50m) =>
            "{\"price\":" + price.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"quantity\":" + quantity.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"baggageUnit\":\"" + unit + "\"}";

        private static FlightItinerary CcuIxbBom(params FlightPassenger[] passengers)
        {
            var itinerary = DelJaiBlr(passengers);
            itinerary.Segments[0].Origin = new Airport { AirportCode = "CCU" };
            itinerary.Segments[0].Destination = new Airport { AirportCode = "IXB" };
            itinerary.Segments[1].Origin = new Airport { AirportCode = "IXB" };
            itinerary.Segments[1].Destination = new Airport { AirportCode = "BOM" };
            return itinerary;
        }

        private static FlightPassenger Named(string first, string last, string? paid = null) =>
            new() { FirstName = first, LastName = last, Type = PassengerType.Adult, BaggageCode = paid! };

        [Fact]
        public void A_hold_stores_each_passenger_s_own_paid_bag_per_flight_from_GetBooking()
        {
            var itinerary = CcuIxbBom(Named("Gopi", "Chand", "OB_BAGGAGE_3KG,OB_BAGGAGE_3KG"), Named("VINOTH", "TEST", "OB_BAGGAGE_5KG,OB_BAGGAGE_5KG"));

            CoreFaresBookingMapper.Held(itinerary, WithExtras("Booked",
                ("VINOTH", "TEST", "ADT", Extra(5) + "," + Extra(5)), ("Gopi", "Chand", "ADT", Extra(3, price: 43.50m) + "," + Extra(3, price: 43.50m))));

            Assert.Equal(new[] { "3 KG,3 KG", "5 KG,5 KG" }, itinerary.Passenger.Select(p => p.BaggageCode));
        }

        [Fact]
        public void Ticketing_stores_the_same_paid_bag_Pay_Now_and_LCC_included()
        {
            var itinerary = CcuIxbBom(Named("VINOTH", "TEST", "OB_BAGGAGE_5KG,OB_BAGGAGE_5KG"));

            CoreFaresTicketMapper.Map(itinerary, WithExtras("Ticketed", ("VINOTH", "TEST", "ADT", Extra(5) + "," + Extra(10))));

            Assert.Equal("5 KG,10 KG", itinerary.Passenger[0].BaggageCode);
        }

        [Fact]
        public void A_flight_with_no_paid_bag_is_left_empty_so_the_e_ticket_shows_Nil_Baggage()
        {
            var itinerary = CcuIxbBom(Named("VINOTH", "TEST"));

            CoreFaresBookingMapper.Held(itinerary, WithExtras("Booked", ("VINOTH", "TEST", "ADT", Extra(5) + "," + Extra(0))));

            Assert.Equal("5 KG,", itinerary.Passenger[0].BaggageCode);
        }

        [Fact]
        public void An_empty_extraBaggage_list_means_none_was_booked()
        {
            var itinerary = CcuIxbBom(Named("VINOTH", "TEST", "OB_BAGGAGE_5KG,OB_BAGGAGE_5KG"));

            CoreFaresBookingMapper.Held(itinerary, WithExtras("Booked", ("VINOTH", "TEST", "ADT", "")));

            Assert.Equal(",", itinerary.Passenger[0].BaggageCode);
        }

        [Fact]
        public void No_extraBaggage_field_keeps_the_passenger_page_value()
        {
            var itinerary = CcuIxbBom(Named("VINOTH", "TEST", "OB_BAGGAGE_5KG,OB_BAGGAGE_5KG"));

            CoreFaresBookingMapper.Held(itinerary, WithExtras("Booked", ("VINOTH", "TEST", "ADT", null)));

            Assert.Equal("OB_BAGGAGE_5KG,OB_BAGGAGE_5KG", itinerary.Passenger[0].BaggageCode);
        }

        [Fact]
        public void One_entry_per_journey_goes_on_each_of_that_journey_s_flights()
        {
            var segments = new[]
            {
                new FlightInfo { Group = 0, SegmentId = 0 }, new FlightInfo { Group = 0, SegmentId = 1 }, new FlightInfo { Group = 1, SegmentId = 2 }
            };
            var extras = new List<CoreFaresExtraBaggage> { new() { Quantity = 5, BaggageUnit = "kg" }, new() { Quantity = 10, BaggageUnit = "KG" } };

            Assert.Equal(new[] { "5 KG", "5 KG", "10 KG" }, CoreFaresTicketMapper.PaidPerSegment(extras, segments));
        }

        [Fact]
        public void Entries_that_fit_neither_the_flights_nor_the_journeys_keep_the_passenger_page_value()
        {
            var segments = new[] { new FlightInfo { Group = 0, SegmentId = 0 }, new FlightInfo { Group = 0, SegmentId = 1 } };
            var three = new List<CoreFaresExtraBaggage> { new() { Quantity = 5 }, new() { Quantity = 5 }, new() { Quantity = 5 } };

            Assert.Null(CoreFaresTicketMapper.PaidPerSegment(three, segments));
            Assert.Null(CoreFaresTicketMapper.PaidPerSegment(null, segments));
        }

        [Fact]
        public void A_hold_with_no_segments_stores_no_rows_and_does_not_throw()
        {
            var itinerary = new FlightItinerary { Passenger = new[] { Pax(1) } };

            Assert.Empty(CoreFaresBookingMapper.Held(itinerary, GetBooking("Booked", QgktszBaggage)).PtcDetail);
        }
    }
}
