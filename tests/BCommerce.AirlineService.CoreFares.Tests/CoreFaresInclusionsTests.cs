using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Models;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    public class CoreFaresInclusionsTests
    {
        // brandFeature shape and values from a staging BrandedFare answer (21-Dec-2026), trimmed.
        private static CoreFaresFareFamily Family(params (string Group, string Name)[] features) => new()
        {
            Features = new List<CoreFaresBrandFeature>
            {
                new()
                {
                    BrandName = "ECO FLEX",
                    Descriptions = features.Select(f => new CoreFaresBrandFeatureDesc { ServiceGroup = f.Group, CommercialName = f.Name }).ToList(),
                },
            },
        };

        [Fact]
        public void Search_segment_shows_its_bags_only()
        {
            Assert.Equal("Check-in baggage: 30KG, Cabin baggage: 7 KG", CoreFaresInclusions.Build(null, "30KG", "7 KG"));
        }

        [Fact]
        public void Airline_policy_cabin_placeholder_is_not_a_stated_fact()
        {
            Assert.Equal("Check-in baggage: 1PC", CoreFaresInclusions.Build(null, "1PC", CoreFaresConstants.AirlinePolicyCabinBaggage));
            Assert.Null(CoreFaresInclusions.Build(null, null, null));
        }

        [Fact]
        public void Fare_family_features_fill_seat_meal_terms_and_other_services()
        {
            var family = Family(
                ("SA", "PRE RESERVED SEAT ASSIGNMENT|Complimentary"),
                ("ML", "MEAL|Choose a regionally inspired meal"),
                ("BF", "REFUNDABLE TICKET"),
                ("BF", "CHANGEABLE TICKET"),
                ("BF", "110 PERCENT MILES EARNED"),
                ("BG", "CHECKED BAGGAGE"),
                ("IE", "INTERNET ACCESS|All of our aircraft have free Wi-Fi"),
                ("lg", "LOUNGE|Eligible"),
                ("IE", "internet access"));

            Assert.Equal("Fare: ECO FLEX, Check-in baggage: 30KG, Seat: Yes, Meal: Yes, Other services: INTERNET ACCESS; LOUNGE, "
                         + "Cancellation: Allowed, Date change: Allowed",
                CoreFaresInclusions.Build(" ECO FLEX ", "30KG", CoreFaresConstants.AirlinePolicyCabinBaggage, family));
        }

        [Fact]
        public void Family_without_terms_leaves_cancellation_and_change_out()
        {
            Assert.Equal("Fare: ECO SAVER", CoreFaresInclusions.Build("ECO SAVER", null, null, Family(("BF", "70 PERCENT MILES EARNED"))));
        }
    }
}
