using System.Reflection;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Documents.Service;
using BCommerce.Shared;
using BCommerce.Shared.DTOs;
using BCommerce.Shared.Models;
using BCommerce.Shared.Infra.Handler;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    public class ProviderTests
    {
        private static CoreFaresProvider Provider(ProviderSessionData session, CountingFactory? factory = null) =>
            new(factory ?? new CountingFactory(), new MemoryCache(new MemoryCacheOptions()), NullLogger<CoreFaresProvider>.Instance, NoOpDocumentService.Create(),
                new FakePreBookStore())
            {
                providerSessionData = session
            };

        [Fact]
        public void Provider_type_is_CoreFares()
        {
            Assert.Equal(BookingSource.CoreFares, Provider(new ProviderSessionData()).ProviderType);
            Assert.Equal("COREFARES", typeof(BookingSource).GetField(nameof(BookingSource.CoreFares))!
                .GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description);
        }

        [Theory]
        [InlineData(null, "user", "pw")]
        [InlineData("https://x", null, "pw")]
        [InlineData("https://x", "user", null)]
        public async Task Incomplete_supplier_configuration_returns_no_results_and_calls_nothing(string? baseUrl, string? user, string? password)
        {
            var factory = new CountingFactory();
            var session = new ProviderSessionData
            {
                SessionId = "s",
                UserName = user,
                Password = password,
                SuppEndPoints = baseUrl == null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["BaseUrl"] = baseUrl }
            };

            var results = await Provider(session, factory).GetSearchResults(TestData.OneWay());

            Assert.Empty(results);
            Assert.Equal(0, factory.Created);
        }

        [Fact]
        public async Task Operations_of_later_phases_fail_closed_with_a_clear_message()
        {
            var provider = Provider(new ProviderSessionData());

            var answers = new[]
            {
                await provider.GetSeatAvailableSSR(new SearchResult(), "DEL", "BLR", new SeatAvailabilityResp(), string.Empty),
                await provider.Ticket(new FlightItinerary(), new Dictionary<string, string>(), new object()),
                await provider.GetMealDetails(new SearchResult()),
                await provider.CancelFlightItinerary("PNR", "x"),
                await provider.VoidTicket("a", "PNR", "u")
            };

            Assert.All(answers, answer => Assert.IsType<ApiErrorResponse>(answer));
            Assert.Empty(await provider.RetrieveItineraryForImport("PNR"));
        }

        private sealed class CountingFactory : IHttpClientFactory
        {
            public int Created { get; private set; }

            public HttpClient CreateClient(string name)
            {
                Created++;
                return new HttpClient();
            }
        }

        /// <summary>IDocumentService whose every member does nothing (Task-returning members complete at once).</summary>
        public class NoOpDocumentService : DispatchProxy
        {
            public static IDocumentService Create() => Create<IDocumentService, NoOpDocumentService>();

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                var returnType = targetMethod?.ReturnType;
                if (returnType == typeof(Task))
                {
                    return Task.CompletedTask;
                }

                if (returnType is { IsGenericType: true } && returnType.GetGenericTypeDefinition() == typeof(Task<>))
                {
                    var resultType = returnType.GetGenericArguments()[0];
                    var fromResult = typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType);
                    return fromResult.Invoke(null, new[] { resultType.IsValueType ? Activator.CreateInstance(resultType) : null });
                }

                return returnType is { IsValueType: true } && returnType != typeof(void) ? Activator.CreateInstance(returnType) : null;
            }
        }
    }
}
