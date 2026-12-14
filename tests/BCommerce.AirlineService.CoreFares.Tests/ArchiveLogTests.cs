using System.Net;
using System.Reflection;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Documents.Service;
using BCommerce.Shared.Models;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>
    /// Supplier archive (airlinelogs), laid out like the Amadeus package: one folder per booking, every request and
    /// answer with time, method / status, URL, masked headers and body. Release PNR and ticketing are handed the booking's
    /// stored folder, so their files sit with the booking's.
    /// </summary>
    public class ArchiveLogTests
    {
        private const string BookingFolder = "CoreFares/12-Dec-2026/booking-session-7";
        private const string Booked = "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[{\"bookingId\":48560,\"paxId\":1,\"tickets\":[]}]," +
            "\"clientflightDetails\":[{\"status\":\"Booked\",\"pnr\":\"CTO93T\",\"isLCC\":false}]}}";
        private const string Cancelled = "{\"statusCode\":200,\"result\":{\"flightPassengerList\":[{\"bookingId\":48560,\"paxId\":1,\"tickets\":[]}]," +
            "\"clientflightDetails\":[{\"status\":\"Cancelled\",\"pnr\":\"CTO93T\",\"isLCC\":false}]}}";

        private readonly FakeHttpHandler _handler = new();
        private readonly List<(string Bucket, string Path, string Content)> _written = new();

        private CoreFaresProvider Provider(string sessionId)
        {
            var provider = ConfiguredProvider.Over(_handler, documents: RecordingDocumentService.Create(_written));
            provider.providerSessionData.SessionId = sessionId;
            return provider;
        }

        private string Entry(string name) => Assert.Single(_written, w => FileName(w.Path).StartsWith(name + "_", StringComparison.Ordinal)).Content;

        private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

        [Fact]
        public async Task Release_logs_go_into_the_bookings_stored_folder()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, Booked).Enqueue(HttpStatusCode.OK, Cancelled);

            await Provider(BookingFolder).CancelFlightItinerary("CTO93T", "48560");

            Assert.Equal(new[] { "AuthRequest", "AuthResponse", "GetBookingRequest", "GetBookingResponse", "CancelRequest", "CancelResponse" },
                _written.Select(w => FileName(w.Path).Split('_')[0]));
            Assert.All(_written, w => Assert.Equal(("airlinelogs", BookingFolder), (w.Bucket, w.Path[..w.Path.LastIndexOf('/')])));
        }

        [Fact]
        public async Task Ticketing_logs_go_into_the_bookings_stored_folder()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, Cancelled);

            await Provider(BookingFolder + "/").Ticket(new FlightItinerary { PNR = "CTO93T", SupplierLocatorCode = "48560" }, new Dictionary<string, string>(), string.Empty);

            Assert.Contains(_written, w => FileName(w.Path).StartsWith("GetBookingResponse_", StringComparison.Ordinal));
            Assert.All(_written, w => Assert.StartsWith(BookingFolder + "/", w.Path));
        }

        [Fact]
        public async Task A_plain_session_id_logs_under_todays_date_with_no_call_name()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, Cancelled);
            var before = $"CoreFares/{DateTime.Now:dd-MMM-yyyy}/session-1/";

            await Provider("session-1").CancelFlightItinerary("CTO93T", "48560");

            var after = $"CoreFares/{DateTime.Now:dd-MMM-yyyy}/session-1/";
            Assert.All(_written, w => Assert.True(w.Path.StartsWith(before, StringComparison.Ordinal) || w.Path.StartsWith(after, StringComparison.Ordinal), w.Path));
        }

        [Fact]
        public void The_bare_session_id_is_read_from_a_stored_folder()
        {
            var provider = Provider(BookingFolder);

            Assert.Equal("booking-session-7", provider.LogSessionId());
            Assert.Equal(BookingFolder, provider.LogFolderPath(DateTime.Now));
            Assert.Equal("session-1", Provider("session-1").LogSessionId());
        }

        [Fact]
        public async Task Each_file_carries_time_method_url_masked_headers_status_and_body()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, Cancelled);

            await Provider("session-1").CancelFlightItinerary("CTO93T", "48560");

            var request = Entry("GetBookingRequest");
            Assert.Contains("DateTimeUtc : ", request);
            Assert.Contains("Method : GET", request);
            Assert.Contains("URL : https://xtreamapi-staging.corefares.net/Air/GetBooking/48560", request);
            Assert.Contains("  Token: ***", request);
            Assert.Contains("Body :" + Environment.NewLine + "(no body)", request);

            var response = Entry("GetBookingResponse");
            Assert.Contains("ElapsedMs : ", response);
            Assert.Contains("Status : 200 OK", response);
            Assert.Contains("\"status\":\"Cancelled\"", response);
        }

        [Fact]
        public async Task No_password_or_token_reaches_the_archive()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, Cancelled);

            await Provider("session-1").CancelFlightItinerary("CTO93T", "48560");

            Assert.Contains("\"password\":\"***\"", Entry("AuthRequest"));
            Assert.Contains("\"token\":\"***\"", Entry("AuthResponse"));
            Assert.DoesNotContain(_written, w => w.Content.Contains("jwt-1") || w.Content.Contains("\"pw\""));
        }

        [Fact]
        public async Task A_call_that_gets_no_answer_is_still_archived()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).EnqueueFailure(new HttpRequestException("connection reset"));

            await Provider("session-1").CancelFlightItinerary("CTO93T", "48560");

            Assert.Contains("Status : no response (HttpRequestException: connection reset)", Entry("GetBookingResponse"));
        }

        /// <summary>IDocumentService that records every WriteLog (bucket, path, content); every other member does nothing.</summary>
        public class RecordingDocumentService : DispatchProxy
        {
            private List<(string, string, string)> _written = new();

            public static IDocumentService Create(List<(string Bucket, string Path, string Content)> written)
            {
                var service = Create<IDocumentService, RecordingDocumentService>();
                ((RecordingDocumentService)(object)service)._written = written;
                return service;
            }

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                if (targetMethod?.Name == nameof(IDocumentService.WriteLog) && args is { Length: >= 3 })
                {
                    lock (_written)
                    {
                        _written.Add((args[0]?.ToString() ?? string.Empty, args[1]?.ToString() ?? string.Empty, args[2]?.ToString() ?? string.Empty));
                    }
                }

                var returnType = targetMethod?.ReturnType;
                if (returnType is { IsGenericType: true } && returnType.GetGenericTypeDefinition() == typeof(Task<>))
                {
                    var resultType = returnType.GetGenericArguments()[0];
                    var fromResult = typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType);
                    return fromResult.Invoke(null, new[] { resultType.IsValueType ? Activator.CreateInstance(resultType) : null });
                }

                return returnType == typeof(Task) ? Task.CompletedTask : null;
            }
        }
    }
}
