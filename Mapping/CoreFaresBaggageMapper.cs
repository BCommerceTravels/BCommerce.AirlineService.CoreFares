using System.Globalization;
using System.Text.RegularExpressions;
using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;
using BCommerce.Shared.Models;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// Validate's stored extras as the baggage rows GetBaggageDetails returns, in OneAPI's shape: one row per bag, keyed on
    /// the segment's <c>FareInfoKey</c> (the UI groups rows by the segments of each direction and adds their charges up).
    /// An extra tied to a segment goes on that segment; one tied to a whole direction goes on the direction's FIRST segment
    /// only, so a connection does not double its charge. An extra whose place cannot be told is left out (never guessed).
    /// Charges stay in the supplier currency: the Airline API converts them and adds ancillary revenue.
    /// </summary>
    internal static class CoreFaresBaggageMapper
    {
        private const int OnwardDirection = 0;
        private const int ReturnDirection = 1;
        private const int RoundTripDirections = 2;
        private const string BaggageLabel = "Extra baggage";
        private const char DropdownKeySeparator = ':';

        /// <summary>The weight or piece count at the end of a code, e.g. <c>OB_BAGGAGE_20KG</c> → 20 KG.</summary>
        private static readonly Regex WeightSuffix = new(@"(\d+)\s*(KG|PC|PCS)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        public static List<BaggageResponse> Map(IReadOnlyList<CoreFaresAncillary> ancillaries, FlightInfo[][]? flights, string? supplierCurrency,
            out List<string> skipped)
        {
            skipped = new List<string>();
            var rows = new List<BaggageResponse>();
            if (flights == null || flights.Length == 0)
            {
                skipped.Add("the fare has no segments");
                return rows;
            }

            foreach (var ancillary in ancillaries)
            {
                var place = PlaceOf(ancillary, flights, out var reason);
                if (place == null || ancillary.Price < 0)
                {
                    skipped.Add($"{ancillary.ProductCode}: {(place == null ? reason : "negative price")}");
                    continue;
                }

                rows.Add(ToRow(ancillary, place, supplierCurrency));
            }

            return rows;
        }

        /// <summary>The segment the row is keyed on, with the cities it covers; null (with the reason) when it cannot be told.</summary>
        private static Place? PlaceOf(CoreFaresAncillary ancillary, FlightInfo[][] flights, out string reason)
        {
            reason = string.Empty;
            if (ancillary.SegmentIndex != CoreFaresConstants.WholeDirectionSegmentIndex)
            {
                string key = (ancillary.SegmentIndex + 1).ToString(CultureInfo.InvariantCulture);
                var segment = flights.SelectMany(direction => direction ?? Array.Empty<FlightInfo>())
                    .FirstOrDefault(s => s != null && s.FareInfoKey == key);
                reason = $"segment {ancillary.SegmentIndex} is not in the fare";
                return segment == null ? null : PlaceOn(segment, segment.Origin?.AirportCode, segment.Destination?.AirportCode, ref reason);
            }

            int? direction = DirectionOf(ancillary, flights.Length);
            var journey = direction == null ? null : flights[direction.Value];
            if (journey is not { Length: > 0 })
            {
                reason = "its direction (onward or return) cannot be told";
                return null;
            }

            return PlaceOn(journey[0], journey[0].Origin?.AirportCode, journey[^1].Destination?.AirportCode, ref reason);
        }

        /// <summary>A place keyed on the segment's numeric <c>FareInfoKey</c>; null when it has none (a fare mapped before keys existed).</summary>
        private static Place? PlaceOn(FlightInfo segment, string? from, string? to, ref string reason)
        {
            if (int.TryParse(segment.FareInfoKey, NumberStyles.None, CultureInfo.InvariantCulture, out int segmentId))
            {
                return new Place(segmentId, from, to);
            }

            reason = "the fare's segments carry no FareInfoKey (price the flight again)";
            return null;
        }

        /// <summary>Onward from <c>OB_</c> / OutBound…; return from <c>IB_</c> / InBound… on a two-direction fare only.</summary>
        private static int? DirectionOf(CoreFaresAncillary ancillary, int directions)
        {
            if (Marks(ancillary, CoreFaresConstants.OnwardCodePrefix, CoreFaresConstants.OnwardNamePrefix))
            {
                return OnwardDirection;
            }

            return directions == RoundTripDirections && Marks(ancillary, CoreFaresConstants.ReturnCodePrefix, CoreFaresConstants.ReturnNamePrefix)
                ? ReturnDirection
                : null;
        }

        private static bool Marks(CoreFaresAncillary ancillary, string codePrefix, string namePrefix) =>
            (ancillary.ProductCode?.Trim().StartsWith(codePrefix, StringComparison.OrdinalIgnoreCase) ?? false)
            || (ancillary.ProductName?.Trim().StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase) ?? false);

        private static BaggageResponse ToRow(CoreFaresAncillary ancillary, Place place, string? supplierCurrency)
        {
            string code = ancillary.ProductCode!.Trim();
            string? weight = WeightOf(code);
            return new BaggageResponse
            {
                BaggageCode = code,
                AncillaryKey = code,
                BaggageDescription = weight == null ? (string.IsNullOrWhiteSpace(ancillary.ProductName) ? code : ancillary.ProductName.Trim()) : $"{BaggageLabel} {weight}",
                BaggageWeight = weight,
                BaggageCharge = ancillary.Price,
                CurrencyCode = supplierCurrency,
                AncillaryType = CoreFaresConstants.BaggageAncillaryType,
                SegmentId = place.SegmentId,
                Departure = place.From,
                Arrival = place.To,
                BagaggeDropdownKey = code + DropdownKeySeparator + ancillary.Price.ToString(CultureInfo.InvariantCulture)
            };
        }

        private static string? WeightOf(string code)
        {
            var match = WeightSuffix.Match(code);
            return match.Success ? $"{match.Groups[1].Value} {match.Groups[2].Value.ToUpperInvariant()}" : null;
        }

        private sealed record Place(int SegmentId, string? From, string? To);
    }
}
