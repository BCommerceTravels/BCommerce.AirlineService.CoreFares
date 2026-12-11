using System.Net;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <summary>What one CoreFares HTTP call proved. Booking reads it to tell a refusal from an unknown outcome.</summary>
    internal enum CoreFaresCallKind
    {
        /// <summary>HTTP 2xx: <see cref="CoreFaresCall.Body"/> is CoreFares' answer.</summary>
        Answered,

        /// <summary>HTTP 4xx (not 408): CoreFares refused the request, so it did nothing with it.</summary>
        Refused,

        /// <summary>Timeout, transport failure, HTTP 408 or 5xx: CoreFares may or may not have acted.</summary>
        Unknown,

        /// <summary>Nothing was sent (no token: the login failed).</summary>
        NotSent
    }

    /// <summary>The outcome of one CoreFares HTTP call.</summary>
    internal sealed record CoreFaresCall(CoreFaresCallKind Kind, HttpStatusCode? Status, string? Body, string? CorrelationId)
    {
        private const int ServerErrorMin = 500;

        public static readonly CoreFaresCall NotSent = new(CoreFaresCallKind.NotSent, null, null, null);

        public static readonly CoreFaresCall Lost = new(CoreFaresCallKind.Unknown, null, null, null);

        public static CoreFaresCall Answered(HttpStatusCode status, string body, string? correlationId) =>
            new(CoreFaresCallKind.Answered, status, body, correlationId);

        /// <summary>A non-2xx answer: 408 and 5xx prove nothing; any other 4xx is a refusal.</summary>
        public static CoreFaresCall NotSuccessful(HttpStatusCode status, string body) =>
            new(status == HttpStatusCode.RequestTimeout || (int)status >= ServerErrorMin ? CoreFaresCallKind.Unknown : CoreFaresCallKind.Refused,
                status, body, null);
    }
}
