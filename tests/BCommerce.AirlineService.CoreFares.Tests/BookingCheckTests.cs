using System.Net;
using BCommerce.AirlineService.CoreFares.Providers;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>The read-only booking check the Airline API's follow-up of a pending hold uses (design doc §7h).</summary>
    public class BookingCheckTests
    {
        private readonly FakeHttpHandler _handler = new();

        private static string Booking(string status, string? pnr = "CTO93T") =>
            "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[{\"bookingId\":48560,\"referenceNumber\":\"CFR022652783\",\"paxId\":1,\"tickets\":[]}]," +
            "\"clientflightDetails\":[{\"status\":\"" + status + "\",\"pnr\":" + (pnr == null ? "null" : "\"" + pnr + "\"") + ",\"isLCC\":false}]}}";

        private Task<CoreFaresBookingCheck> Check(string? bookingId = "48560") =>
            ConfiguredProvider.Over(_handler).CheckBookingAsync(bookingId);

        [Theory]
        [InlineData("Booked", CoreFaresBookingState.Booked)]
        [InlineData("Pending", CoreFaresBookingState.Pending)]
        [InlineData("BookingInProcess", CoreFaresBookingState.Pending)]
        [InlineData("TicketInProcess", CoreFaresBookingState.Pending)]
        [InlineData("Ticketed", CoreFaresBookingState.Ticketed)]
        [InlineData("UnConfirmed", CoreFaresBookingState.NotBooked)]
        [InlineData("Failed", CoreFaresBookingState.NotBooked)]
        [InlineData("Cancelled", CoreFaresBookingState.Cancelled)]
        [InlineData("Reserved", CoreFaresBookingState.Unknown)]
        public async Task One_GetBooking_gives_the_state_the_PNR_and_CoreFares_own_status(string status, CoreFaresBookingState state)
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, Booking(status));

            var check = await Check();

            Assert.Equal((state, "CTO93T", status), (check.State, check.Pnr, check.Status));
            var read = Assert.Single(_handler.Requests, r => r.Uri.Contains("/Air/GetBooking/", StringComparison.Ordinal));
            Assert.Equal(("GET", true), (read.Method, read.Uri.EndsWith("/Air/GetBooking/48560", StringComparison.Ordinal)));
        }

        [Theory]
        [InlineData(HttpStatusCode.InternalServerError, "{}")]
        [InlineData(HttpStatusCode.OK, "not json")]
        public async Task An_unanswered_or_unreadable_read_is_unknown(HttpStatusCode status, string body)
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(status, body);

            Assert.Equal(CoreFaresBookingCheck.Unknown, await Check());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("CFR022652783")]
        [InlineData("0")]
        public async Task A_missing_or_invalid_booking_id_is_unknown_without_any_call(string? bookingId)
        {
            Assert.Equal(CoreFaresBookingState.Unknown, (await Check(bookingId)).State);
            Assert.Empty(_handler.Requests);
        }
    }
}
