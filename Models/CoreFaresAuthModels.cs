using System.Text.Json.Serialization;

namespace BCommerce.AirlineService.CoreFares.Models
{
    /// <summary>Body of <c>POST /api/Auth/login</c>.</summary>
    internal sealed class CoreFaresAuthRequest
    {
        [JsonPropertyName("username")]
        public string? Username { get; init; }

        [JsonPropertyName("password")]
        public string? Password { get; init; }
    }

    /// <summary><c>result</c> of the login response.</summary>
    internal sealed class CoreFaresAuthResult
    {
        [JsonPropertyName("token")]
        public string? Token { get; init; }
    }

    /// <summary>
    /// Envelope every CoreFares response uses: <c>{ statusCode, message, result }</c>.
    /// </summary>
    internal sealed class CoreFaresEnvelope<T>
    {
        [JsonPropertyName("statusCode")]
        public int StatusCode { get; init; }

        [JsonPropertyName("message")]
        public string? Message { get; init; }

        [JsonPropertyName("result")]
        public T? Result { get; init; }
    }
}
