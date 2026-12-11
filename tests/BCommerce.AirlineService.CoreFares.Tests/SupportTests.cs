using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Mapping;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    public class SupportTests
    {
        [Fact]
        public void Redactor_masks_password_and_token_and_keeps_the_rest()
        {
            const string json = "{\"username\":\"agent\",\"password\":\"p\\\"w\",\"result\":{\"Token\":\"eyJ.x.y\"},\"message\":\"ok\"}";

            var redacted = SupplierLogRedactor.RedactJson(json);

            Assert.Equal("{\"username\":\"agent\",\"password\":\"***\",\"result\":{\"Token\":\"***\"},\"message\":\"ok\"}", redacted);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void Redactor_passes_empty_input_through(string? input)
        {
            Assert.Equal(input, SupplierLogRedactor.RedactJson(input));
        }

        [Fact]
        public void Journey_key_round_trips()
        {
            var key = new CoreFaresJourneyKey("cb4ae8ad-a2e1", 3536, "corr");

            Assert.Equal("CoreFares|cb4ae8ad-a2e1|3536|corr", key.Format());
            Assert.True(CoreFaresJourneyKey.TryParse(key.Format(), out var parsed));
            Assert.Equal(key, parsed);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Seeru|a|b|c")]
        [InlineData("CoreFares|s|not-a-number|c")]
        [InlineData("CoreFares||1|c")]
        [InlineData("CoreFares|s|1")]
        public void Journey_key_rejects_foreign_or_broken_values(string? value)
        {
            Assert.False(CoreFaresJourneyKey.TryParse(value, out var key));
            Assert.Null(key);
        }
    }
}
