using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// The standard inclusions line of a CoreFares segment (<see cref="FlightInfo.Inclusions"/>): the brand, the adult checked
    /// and cabin bag, and, for a fare family, its <c>brandFeature</c> list by service group (SA seat, ML meal, BF refundable /
    /// changeable ticket, every other group except bags as other services). Only what CoreFares states: the "As Per Airline
    /// Policy" cabin placeholder is left out. Display only; <c>UapiSegmentRefKey</c> keeps its features text unchanged.
    /// </summary>
    internal static class CoreFaresInclusions
    {
        private const string SeatGroup = "SA";
        private const string MealGroup = "ML";
        private const string FareTermsGroup = "BF";
        private const string BaggageGroup = "BG";
        private const char DescriptionSeparator = '|';
        private const string ValueSeparator = "; ";
        private const string Allowed = "Allowed";

        public static string? Build(string? fare, string? checkedBaggage, string? cabinBaggage, CoreFaresFareFamily? family = null)
        {
            var features = Features(family);
            var fareTerms = Named(features, FareTermsGroup);

            return FlightInclusionsLine.Build(new FlightInclusionsParts
            {
                Fare = CoreFaresSearchResultMapper.Trimmed(fare),
                CheckedBaggage = checkedBaggage,
                CabinBaggage = string.Equals(cabinBaggage, CoreFaresConstants.AirlinePolicyCabinBaggage, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : cabinBaggage,
                Seat = Named(features, SeatGroup).Count > 0 ? FlightInclusionsLine.Yes : null,
                Meal = Named(features, MealGroup).Count > 0 ? FlightInclusionsLine.Yes : null,
                OtherServices = Joined(features
                    .Where(f => f.Group is not (SeatGroup or MealGroup or FareTermsGroup or BaggageGroup))
                    .Select(f => f.Name)),
                Cancellation = fareTerms.Any(n => n.Contains("REFUND", StringComparison.OrdinalIgnoreCase)) ? Allowed : null,
                DateChange = fareTerms.Any(n => n.Contains("CHANGE", StringComparison.OrdinalIgnoreCase)) ? Allowed : null,
            });
        }

        // (service group, commercial name without its "|long description" tail) of every feature of every brandFeature entry.
        private static List<(string Group, string Name)> Features(CoreFaresFareFamily? family) =>
            (family?.Features ?? Enumerable.Empty<CoreFaresBrandFeature?>())
                .SelectMany(f => f?.Descriptions ?? Enumerable.Empty<CoreFaresBrandFeatureDesc?>())
                .Select(d => (Group: (d?.ServiceGroup ?? string.Empty).Trim().ToUpperInvariant(),
                              Name: CoreFaresSearchResultMapper.Trimmed(d?.CommercialName?.Split(DescriptionSeparator)[0])))
                .Where(f => f.Name != null)
                .Select(f => (f.Group, f.Name!))
                .ToList();

        private static List<string> Named(List<(string Group, string Name)> features, string group) =>
            features.Where(f => f.Group == group).Select(f => f.Name).ToList();

        private static string? Joined(IEnumerable<string> names)
        {
            var distinct = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return distinct.Count == 0 ? null : string.Join(ValueSeparator, distinct);
        }
    }
}
