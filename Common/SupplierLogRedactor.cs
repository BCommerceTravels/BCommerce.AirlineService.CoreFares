using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace BCommerce.AirlineService.CoreFares.Common
{
    /// <summary>
    /// Masks CoreFares credentials in the COPY of a payload written to the supplier archive (MinIO "airlinelogs").
    /// What is sent to CoreFares, parsed and returned is never touched. Everything that is not a credential is kept
    /// verbatim so the archive stays useful for supplier disputes.
    /// </summary>
    internal static class SupplierLogRedactor
    {
        internal const string Mask = "***";

        /// <summary>Archived instead of the payload if a pattern times out: fail closed, never the raw text.</summary>
        internal const string RedactionTimedOutMarker = "(payload withheld: credential redaction timed out)";

        private const RegexOptions PatternOptions = RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        private const string JsonReplacement = "${key}\"" + Mask + "\"";
        private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);

        // "password" (login request) and "token" (login response result.token).
        private static readonly Regex SecretJsonProperty = new(
            @"(?<key>""(?:password|token|access_?token|refresh_?token)""\s*:\s*)""(?:[^""\\]|\\.)*""",
            PatternOptions, MatchTimeout);

        // CoreFares carries the JWT as "Token: Bearer <jwt>" on every call; the others are masked as for every supplier.
        private static readonly HashSet<string> CredentialHeaders = new(StringComparer.OrdinalIgnoreCase)
        {
            "Token", "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie"
        };

        /// <summary>Masks the string value of password / token properties (case-insensitive).</summary>
        [return: NotNullIfNotNull(nameof(json))]
        internal static string? RedactJson(string? json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return json;
            }

            try
            {
                return SecretJsonProperty.Replace(json, JsonReplacement);
            }
            catch (RegexMatchTimeoutException)
            {
                // Deliberate fail-closed: the archive gets a visible marker rather than an unredacted secret.
                return RedactionTimedOutMarker;
            }
        }

        /// <summary>The mask for a credential-bearing header, otherwise the values joined.</summary>
        internal static string MaskHeaderValue(string headerName, IEnumerable<string> headerValues)
            => CredentialHeaders.Contains(headerName) ? Mask : string.Join(", ", headerValues);
    }
}
