using System.Net;
using System.Text;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>Answers queued responses in order (none left = no answer) and records every request it receives.</summary>
    internal sealed class FakeHttpHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _responses = new();

        public List<RecordedRequest> Requests { get; } = new();

        public FakeHttpHandler Enqueue(HttpStatusCode status, string body, params (string Name, string Value)[] headers)
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            foreach (var (name, value) in headers)
            {
                response.Headers.TryAddWithoutValidation(name, value);
            }

            _responses.Enqueue(() => response);
            return this;
        }

        /// <summary>The next request fails in transport (timeout, reset): the supplier may or may not have acted.</summary>
        public FakeHttpHandler EnqueueFailure(Exception failure)
        {
            _responses.Enqueue(() => throw failure);
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(
                request.RequestUri!.ToString(),
                request.Headers.TryGetValues("Token", out var token) ? token.First() : null,
                request.Headers.TryGetValues("X-Correlation-ID", out var values) ? values.First() : null,
                body,
                request.Method.Method,
                request.Headers.Authorization != null));
            // Nothing queued = no answer (a transport failure), as when the supplier does not respond.
            return _responses.Count == 0 ? throw new HttpRequestException("FakeHttpHandler: no response queued") : _responses.Dequeue()();
        }
    }

    /// <param name="Authorization">The value of CoreFares' <c>Token</c> header (the auth header it reads).</param>
    /// <param name="HasAuthorizationHeader">Whether a standard <c>Authorization</c> header was sent (CoreFares rejects it).</param>
    internal sealed record RecordedRequest(string Uri, string? Authorization, string? Correlation, string? Body, string Method, bool HasAuthorizationHeader = false);
}
