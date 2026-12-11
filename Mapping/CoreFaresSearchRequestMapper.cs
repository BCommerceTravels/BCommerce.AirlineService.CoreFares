using System.Globalization;
using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>Maps the platform <see cref="SearchRequest"/> to the CoreFares <c>/Air/Search</c> body.</summary>
    internal static class CoreFaresSearchRequestMapper
    {
        private const string DateFormat = "yyyy-MM-dd";
        private const int RoundTripSegmentCount = 2;

        /// <summary>Returns <c>null</c> when the request has no segment to search.</summary>
        public static CoreFaresSearchRequest? Map(SearchRequest request)
        {
            var segments = request?.Segments?.Where(s => s != null).ToArray();
            if (segments is not { Length: > 0 })
            {
                return null;
            }

            var travelType = ResolveTravelType(request!.Type, segments);
            bool isMultiCity = travelType == CoreFaresConstants.TravelTypeMultiCity;
            var first = segments[0];

            return new CoreFaresSearchRequest
            {
                AirTravelType = travelType,
                IsMultiDestination = isMultiCity,
                Origin = isMultiCity ? null : Code(first.Origin),
                Destination = isMultiCity ? null : Code(first.Destination),
                DepartureDateTime = isMultiCity ? null : FormatDate(first.PreferredDepartureTime),
                ReturnDateTime = travelType == CoreFaresConstants.TravelTypeRoundTrip ? FormatDate(segments[1].PreferredDepartureTime) : null,
                MultiCitySegments = isMultiCity ? segments.Select(ToMultiCitySegment).ToList() : null,
                AdultCount = Math.Max(1, request.AdultCount),
                ChildCount = Math.Max(0, request.ChildCount),
                InfantCount = Math.Max(0, request.InfantCount),
                CabinClass = MapCabin(first.flightCabinClass),
                IncludeCarrier = JoinPreferredAirlines(segments)
            };
        }

        /// <summary>
        /// One segment is one-way. Two segments are a round trip when the request says so or when the second
        /// segment flies the first one back; anything else with several segments is multi-city.
        /// </summary>
        internal static string ResolveTravelType(SearchType type, FlightSegment[] segments)
        {
            if (segments.Length == 1)
            {
                return CoreFaresConstants.TravelTypeOneWay;
            }

            bool isReturnShape = segments.Length == RoundTripSegmentCount
                && SameCode(segments[0].Origin, segments[1].Destination)
                && SameCode(segments[0].Destination, segments[1].Origin);

            return type != SearchType.MultiWay && isReturnShape
                ? CoreFaresConstants.TravelTypeRoundTrip
                : CoreFaresConstants.TravelTypeMultiCity;
        }

        internal static string MapCabin(CabinClass cabin) => cabin switch
        {
            CabinClass.PremiumEconomy => CoreFaresConstants.CabinPremiumEconomy,
            CabinClass.Business or CabinClass.PremiumBusiness => CoreFaresConstants.CabinBusiness,
            CabinClass.First => CoreFaresConstants.CabinFirst,
            _ => CoreFaresConstants.CabinEconomy
        };

        private static CoreFaresMultiCitySegment ToMultiCitySegment(FlightSegment segment) => new()
        {
            Origin = Code(segment.Origin),
            Destination = Code(segment.Destination),
            DepartureDate = FormatDate(segment.PreferredDepartureTime)
        };

        private static string JoinPreferredAirlines(IEnumerable<FlightSegment> segments)
        {
            var airlines = segments
                .SelectMany(s => s.PreferredAirlines ?? Enumerable.Empty<string>())
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Select(a => a.Trim().ToUpperInvariant())
                .Distinct();
            return string.Join(",", airlines);
        }

        private static string FormatDate(DateTime date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

        private static string Code(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

        private static bool SameCode(string? left, string? right) =>
            string.Equals(Code(left), Code(right), StringComparison.Ordinal);
    }
}
