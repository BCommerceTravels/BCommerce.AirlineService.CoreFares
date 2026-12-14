using System.Net;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared.Infra.Handler;
using BCommerce.Shared.Models;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>Release PNR = CoreFares Cancel (design doc §7f).</summary>
    public class ReleaseTests
    {
        private const string Pnr = "CTO93T";
        private const long BookingId = 48560;
        private const string GetBookingPath = "/Air/GetBooking/48560";
        private const string CancelPath = "/Air/Cancel/48560";

        private readonly FakeHttpHandler _handler = new();

        private Task<ApiResponseHandler> Release(string bookingId = "48560") =>
            ConfiguredProvider.Over(_handler).CancelFlightItinerary(Pnr, bookingId);

        private FakeHttpHandler LoggedIn() => _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk);

        private static string BookingBody(string status, bool isLcc = false) =>
            "{\"statusCode\":200,\"result\":{" +
            "\"flightPassengerList\":[{\"bookingId\":" + BookingId + ",\"referenceNumber\":\"CFR022652783\",\"paxId\":1,\"tickets\":[]}]," +
            "\"clientflightDetails\":[{\"status\":\"" + status + "\",\"pnr\":\"" + Pnr + "\",\"isLCC\":" + (isLcc ? "true" : "false") + "}]}}";

        private int Calls(string path) => _handler.Requests.Count(r => r.Uri.EndsWith(path, StringComparison.Ordinal));

        private static string ErrorOf(ApiResponseHandler answer) => Assert.IsType<ApiErrorResponse>(answer).Error;

        [Fact]
        public async Task Booked_hold_is_cancelled_and_the_stored_pnr_is_echoed()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked")).Enqueue(HttpStatusCode.OK, BookingBody("Cancelled"));

            var answer = await Release();

            var released = Assert.IsType<ReleasePnrResponse>(Assert.IsType<ApiOkResponse>(answer).Result);
            Assert.Equal((Pnr, CoreFaresProvider.ReleasePnrMessage), (released.PNR, released.Message));
            var cancel = Assert.Single(_handler.Requests, r => r.Uri.EndsWith(CancelPath, StringComparison.Ordinal));
            Assert.Equal(("GET", "Bearer jwt-1", null), (cancel.Method, cancel.Authorization, cancel.Body));
            Assert.False(cancel.HasAuthorizationHeader);
            Assert.Equal(1, Calls(GetBookingPath)); // read before cancelling, nothing after a proven cancel
        }

        [Fact]
        public async Task Already_cancelled_at_CoreFares_is_released_without_sending_cancel()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Cancelled"));

            Assert.IsType<ApiOkResponse>(await Release());
            Assert.Equal(0, Calls(CancelPath));
        }

        [Fact]
        public async Task Lcc_booking_is_refused_without_sending_cancel()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked", isLcc: true));

            Assert.Equal(CoreFaresReleaseService.LccMessage, ErrorOf(await Release()));
            Assert.Equal(0, Calls(CancelPath));
        }

        [Theory]
        [InlineData("Ticketed")]
        [InlineData("TicketInProcess")]
        [InlineData("Pending")]
        [InlineData("BookingInProcess")]
        public async Task Ticketed_or_moving_booking_is_refused_without_sending_cancel(string status)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody(status));

            Assert.Equal(CoreFaresReleaseService.TicketedMessage, ErrorOf(await Release()));
            Assert.Equal(0, Calls(CancelPath));
        }

        [Theory]
        [InlineData("Failed")]
        [InlineData("UnConfirmed")]
        [InlineData("SomethingNew")]
        public async Task Booking_that_is_not_a_hold_is_refused_naming_its_status(string status)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody(status));

            Assert.Contains($"'{status}'", ErrorOf(await Release()));
            Assert.Equal(0, Calls(CancelPath));
        }

        [Theory]
        [InlineData(HttpStatusCode.InternalServerError, "{}")]
        [InlineData(HttpStatusCode.OK, "not json")]
        [InlineData(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":{}}")]
        public async Task Unreadable_booking_fails_closed_without_sending_cancel(HttpStatusCode status, string body)
        {
            LoggedIn().Enqueue(status, body);

            Assert.Equal(CoreFaresReleaseService.NotReadMessage, ErrorOf(await Release()));
            Assert.Equal(0, Calls(CancelPath));
        }

        [Fact]
        public async Task Cancel_refused_by_CoreFares_shows_its_reason_and_is_not_rechecked()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked"))
                .Enqueue(HttpStatusCode.UnprocessableEntity, "{\"message\":\"Cancellation window closed\"}");

            var error = ErrorOf(await Release());

            Assert.Contains("Cancellation window closed", error);
            Assert.Equal(1, Calls(GetBookingPath));
        }

        [Fact]
        public async Task Cancel_lost_in_transport_is_confirmed_by_get_booking_and_never_resent()
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked"))
                .EnqueueFailure(new TaskCanceledException("deadline"))
                .Enqueue(HttpStatusCode.OK, BookingBody("Cancelled"));

            Assert.IsType<ApiOkResponse>(await Release());
            Assert.Equal((1, 2), (Calls(CancelPath), Calls(GetBookingPath)));
        }

        [Theory]
        [InlineData(HttpStatusCode.InternalServerError, "{}")]
        [InlineData(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":{\"clientflightDetails\":[{\"status\":\"Booked\"}]}}")]
        public async Task Unproven_cancel_still_booked_is_reported_not_confirmed(HttpStatusCode cancelStatus, string cancelBody)
        {
            LoggedIn().Enqueue(HttpStatusCode.OK, BookingBody("Booked"))
                .Enqueue(cancelStatus, cancelBody)
                .Enqueue(HttpStatusCode.OK, BookingBody("Booked"));

            Assert.Equal(CoreFaresReleaseService.NotConfirmedMessage, ErrorOf(await Release()));
            Assert.Equal(1, Calls(CancelPath));
        }

        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData("UR")]
        [InlineData("0")]
        [InlineData("-48560")]
        [InlineData("48560|x")]
        public async Task Missing_or_invalid_booking_id_is_refused_without_any_call(string bookingId)
        {
            Assert.Equal(CoreFaresProvider.MissingBookingIdMessage, ErrorOf(await Release(bookingId)));
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task Incomplete_supplier_configuration_is_refused_without_any_call()
        {
            var provider = ConfiguredProvider.Over(_handler);
            provider.providerSessionData.Password = string.Empty;

            Assert.Equal(CoreFaresProvider.ReleaseNotConfiguredMessage, ErrorOf(await provider.CancelFlightItinerary(Pnr, "48560")));
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task Failed_login_sends_nothing_and_cancels_nothing()
        {
            _handler.Enqueue(HttpStatusCode.Unauthorized, "{}");

            Assert.Equal(CoreFaresReleaseService.NotReadMessage, ErrorOf(await Release()));
            Assert.Equal(0, Calls(CancelPath));
        }
    }
}
