using BCommerce.AirlineService.CoreFares.Common;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// The CoreFares handles a later call needs (Branded Fare, Fare Rules, Validate, Book all take
    /// <c>searchIdentifier</c> + <c>flightOptionId</c> and the session's <c>X-Correlation-ID</c>).
    /// Carried in <c>SearchResult.JourneySellKey</c>, the common supplier-trace field (GetFares, Seeru).
    /// Format: <c>CoreFares|{searchIdentifier}|{flightOptionId}|{correlationId}</c>, plus <c>|{brandId}</c> for a branded
    /// fare family loaded through FareOffers (Validate, Fare Rules, PreBook and Book then send that <c>brandId</c>).
    /// </summary>
    internal sealed record CoreFaresJourneyKey(string SearchIdentifier, long FlightOptionId, string CorrelationId, long? BrandId = null)
    {
        private const char Separator = '|';
        private const int PartCount = 4;
        private const int BrandedPartCount = 5;

        public string Format() => BrandId is { } brandId
            ? string.Join(Separator, CoreFaresConstants.JourneyKeyPrefix, SearchIdentifier, FlightOptionId, CorrelationId, brandId)
            : string.Join(Separator, CoreFaresConstants.JourneyKeyPrefix, SearchIdentifier, FlightOptionId, CorrelationId);

        /// <summary>
        /// True when the handles a CoreFares answer echoes are this option. An omitted echo (empty / 0) is not a
        /// mismatch; an echoed handle that differs means another fare, which is never used.
        /// </summary>
        public bool IsEchoedBy(string? echoedSearchIdentifier, long echoedFlightOptionId)
        {
            bool sameSearch = string.IsNullOrWhiteSpace(echoedSearchIdentifier)
                || string.Equals(echoedSearchIdentifier, SearchIdentifier, StringComparison.OrdinalIgnoreCase);
            bool sameOption = echoedFlightOptionId == 0 || echoedFlightOptionId == FlightOptionId;
            return sameSearch && sameOption;
        }

        /// <summary>Reads a key built by <see cref="Format"/>; any other value gives <c>false</c>.</summary>
        public static bool TryParse(string? value, out CoreFaresJourneyKey? key)
        {
            key = null;
            var parts = value?.Split(Separator);
            if (parts is not { Length: PartCount or BrandedPartCount }
                || parts[0] != CoreFaresConstants.JourneyKeyPrefix
                || string.IsNullOrWhiteSpace(parts[1])
                || !long.TryParse(parts[2], out var flightOptionId))
            {
                return false;
            }

            long? brandId = null;
            if (parts.Length == BrandedPartCount)
            {
                if (!long.TryParse(parts[4], out var brand))
                {
                    return false;
                }

                brandId = brand;
            }

            key = new CoreFaresJourneyKey(parts[1], flightOptionId, parts[3], brandId);
            return true;
        }
    }
}
