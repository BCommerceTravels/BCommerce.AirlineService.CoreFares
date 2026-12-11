using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared.DTOs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>A provider configured like the Airline API does it, talking to a <see cref="FakeHttpHandler"/>.</summary>
    internal static class ConfiguredProvider
    {
        internal const string LoginOk = "{\"statusCode\":200,\"result\":{\"token\":\"jwt-1\"}}";

        /// <param name="bookingDelay">Replaces the wait between GetBooking polls (default: none).</param>
        /// <param name="preBookStore">Where BookSSR's PreBook token waits (default: a new empty in-memory store).</param>
        internal static CoreFaresProvider Over(HttpMessageHandler handler, Func<TimeSpan, Task>? bookingDelay = null, ICoreFaresPreBookStore? preBookStore = null) =>
            new(new FixedFactory(handler), new MemoryCache(new MemoryCacheOptions()), NullLogger<CoreFaresProvider>.Instance, ProviderTests.NoOpDocumentService.Create(),
                preBookStore ?? new FakePreBookStore())
            {
                BookingDelay = bookingDelay ?? (_ => Task.CompletedTask),
                providerSessionData = new ProviderSessionData
                {
                    SessionId = "session-1",
                    UserName = "agent",
                    Password = "pw",
                    AgentCurrency = "BHD",
                    SupplierCurrency = "USD",
                    SuppEndPoints = new Dictionary<string, string> { ["BaseUrl"] = "https://xtreamapi-staging.corefares.net" }
                }
            };

        private sealed class FixedFactory : IHttpClientFactory
        {
            private readonly HttpMessageHandler _handler;

            public FixedFactory(HttpMessageHandler handler) => _handler = handler;

            public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
        }
    }
}
