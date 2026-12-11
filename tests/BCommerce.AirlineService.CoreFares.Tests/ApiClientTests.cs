using System.Net;
using System.Text;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    public class ApiClientTests
    {
        private const string BaseUrl = "https://xtreamapi-staging.corefares.net/";
        private const string Password = "s3cret-pw";
        private const string Token = "eyJhbGciOiJIUzI1NiJ9.test.sig";
        private const string LoginOk = "{\"statusCode\":200,\"message\":\"POST Request successful.\",\"result\":{\"token\":\"" + Token + "\"}}";

        private static readonly string SearchOk =
            "{\"statusCode\":200,\"message\":\"POST Request successful.\",\"result\":[" +
            "{\"searchIdentifier\":\"s-1\",\"flightOptionId\":\"3536\",\"totalFare\":3050.63,\"isLCC\":true," +
            "\"airFlightSegments\":[{\"origin\":\"DEL\",\"destination\":\"BLR\",\"departureDateTime\":\"2026-04-15T19:00:00\",\"journeyDuration\":\"175\",\"flightNumber\":\"6E2487\",\"marketingAirline\":\"6E\"}]," +
            "\"airCalculatedFlightFares\":[{\"singleAdtBaseFare\":2566.86,\"singleAdtTax\":465.77,\"singleAdtGST\":18.0,\"adtCount\":1,\"branchCurrency\":\"INR\"}]}," +
            "{\"searchIdentifier\":\"s-1\",\"flightOptionId\":{\"broken\":true}}" +
            "]}";

        private readonly FakeHttpHandler _handler = new();
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly List<string> _archived = new();

        private CoreFaresApiClient Client() =>
            new(new HttpClient(_handler), _cache, NullLogger.Instance, (name, content) => { _archived.Add($"{name}:{content}"); return Task.CompletedTask; });

        private static CoreFaresAccount Account(string user = "agent-a") => new(BaseUrl, user, Password);

        private static Task<BCommerce.AirlineService.CoreFares.Providers.CoreFaresSearchCall?> Search(CoreFaresApiClient client, CoreFaresAccount account) =>
            client.SearchAsync(account, CoreFaresSearchRequestMapper.Map(TestData.OneWay())!, "our-corr", "session-1");

        [Fact]
        public async Task Search_logs_in_sends_bearer_and_reads_options()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk);
            _handler.Enqueue(HttpStatusCode.OK, SearchOk, ("X-Correlation-ID", "supplier-corr"));

            var call = await Search(Client(), Account());

            Assert.NotNull(call);
            Assert.Single(call!.Options);
            Assert.Equal(1, call.UnreadableOptions); // the broken option is skipped, the good one kept
            Assert.Equal("supplier-corr", call.CorrelationId);
            Assert.EndsWith("/api/Auth/login", _handler.Requests[0].Uri);
            Assert.EndsWith("/Air/Search", _handler.Requests[1].Uri);
            // CoreFares reads "Token: Bearer <jwt>" and refuses a standard Authorization header ("The token field is required").
            Assert.Equal("Bearer " + Token, _handler.Requests[1].Authorization);
            Assert.False(_handler.Requests[1].HasAuthorizationHeader);
            Assert.Equal("our-corr", _handler.Requests[1].Correlation);
        }

        [Fact]
        public async Task Token_is_reused_for_the_same_account_and_separate_per_account()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk);
            _handler.Enqueue(HttpStatusCode.OK, SearchOk);
            _handler.Enqueue(HttpStatusCode.OK, SearchOk);
            _handler.Enqueue(HttpStatusCode.OK, LoginOk);
            _handler.Enqueue(HttpStatusCode.OK, SearchOk);

            await Search(Client(), Account("agent-a"));
            await Search(Client(), Account("agent-a"));
            await Search(Client(), Account("agent-b"));

            Assert.Equal(2, _handler.Requests.Count(r => r.Uri.EndsWith("/api/Auth/login")));
        }

        [Fact]
        public async Task Unauthorized_search_logs_in_again_and_retries_once()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk);
            _handler.Enqueue(HttpStatusCode.Unauthorized, "");
            _handler.Enqueue(HttpStatusCode.OK, LoginOk);
            _handler.Enqueue(HttpStatusCode.OK, SearchOk);

            var call = await Search(Client(), Account());

            Assert.NotNull(call);
            Assert.Equal(4, _handler.Requests.Count);
        }

        [Fact]
        public async Task Second_unauthorized_gives_no_results_and_no_third_attempt()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk);
            _handler.Enqueue(HttpStatusCode.Unauthorized, "");
            _handler.Enqueue(HttpStatusCode.OK, LoginOk);
            _handler.Enqueue(HttpStatusCode.Unauthorized, "");

            var call = await Search(Client(), Account());

            Assert.Null(call);
            Assert.Equal(4, _handler.Requests.Count);
        }

        [Fact]
        public async Task Failed_login_gives_no_results_and_caches_nothing()
        {
            _handler.Enqueue(HttpStatusCode.BadRequest, "{\"statusCode\":400,\"message\":\"Invalid credentials\"}");
            _handler.Enqueue(HttpStatusCode.OK, LoginOk);
            _handler.Enqueue(HttpStatusCode.OK, SearchOk);

            Assert.Null(await Search(Client(), Account()));
            Assert.NotNull(await Search(Client(), Account()));
        }

        [Fact]
        public async Task Server_error_or_non_json_answer_gives_no_results()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk);
            _handler.Enqueue(HttpStatusCode.InternalServerError, "oops");
            Assert.Null(await Search(Client(), Account()));

            _handler.Enqueue(HttpStatusCode.OK, "<html>maintenance</html>");
            Assert.Null(await Search(Client(), Account()));
        }

        [Fact]
        public async Task Archive_never_contains_password_or_token()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk);
            _handler.Enqueue(HttpStatusCode.OK, SearchOk);

            await Search(Client(), Account());

            Assert.NotEmpty(_archived);
            Assert.DoesNotContain(_archived, entry => entry.Contains(Password) || entry.Contains(Token));
            Assert.Contains(_archived, entry => entry.StartsWith("AuthResponse:") && entry.Contains("\"token\":\"***\""));
        }

        [Fact]
        public void Token_cache_key_holds_no_credential_and_differs_per_user()
        {
            var a = Account("agent-a").TokenCacheKey;

            Assert.DoesNotContain("agent-a", a);
            Assert.DoesNotContain(Password, a);
            Assert.NotEqual(a, Account("agent-b").TokenCacheKey);
            Assert.Equal(a, new CoreFaresAccount(BaseUrl.TrimEnd('/'), "agent-a", "other-password").TokenCacheKey);
        }
    }
}
