using BCommerce.AirlineService.CoreFares.Common;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    public class SupplierLoginTests
    {
        [Fact]
        public void ConfigListValue_WinsOverLegacyProperty()
        {
            var cfg = new Dictionary<string, string> { ["UserName"] = "cfg-user", ["Password"] = "cfg-pass" };

            Assert.Equal("cfg-user", SupplierLogin.UserName(cfg, "old-user"));
            Assert.Equal("cfg-pass", SupplierLogin.Password(cfg, "old-pass"));
        }

        [Theory]
        [InlineData(false, null)]
        [InlineData(true, "")]
        public void MissingOrEmptyKey_FallsBackToLegacyProperty(bool keyPresent, string? value)
        {
            var cfg = new Dictionary<string, string>();
            if (keyPresent)
            {
                cfg["UserName"] = value!;
                cfg["Password"] = value!;
            }

            Assert.Equal("old-user", SupplierLogin.UserName(cfg, "old-user"));
            Assert.Equal("old-pass", SupplierLogin.Password(cfg, "old-pass"));
        }

        [Fact]
        public void NullConfigList_FallsBackToLegacyProperty()
        {
            Assert.Equal("old-user", SupplierLogin.UserName(null, "old-user"));
            Assert.Equal("old-pass", SupplierLogin.Password(null, "old-pass"));
        }

        [Fact]
        public void NothingAvailable_ReturnsEmptyString()
        {
            Assert.Equal(string.Empty, SupplierLogin.UserName(null, null));
            Assert.Equal(string.Empty, SupplierLogin.Password(new Dictionary<string, string>(), null));
        }
    }
}
