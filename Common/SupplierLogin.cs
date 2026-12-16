namespace BCommerce.AirlineService.CoreFares.Common
{
    /// <summary>
    /// Reads the supplier login from the session's SuppConfigList (keys match Shared.Infra
    /// IntegrationSecretKeys). The legacy UserName / Password session properties are used only
    /// when the key is missing or empty, until every package reads the config list.
    /// </summary>
    internal static class SupplierLogin
    {
        internal const string UserNameKey = "UserName";
        internal const string PasswordKey = "Password";

        internal static string UserName(IDictionary<string, string>? suppConfigList, string? legacyUserName)
            => Resolve(suppConfigList, UserNameKey, legacyUserName);

        internal static string Password(IDictionary<string, string>? suppConfigList, string? legacyPassword)
            => Resolve(suppConfigList, PasswordKey, legacyPassword);

        private static string Resolve(IDictionary<string, string>? suppConfigList, string key, string? legacyValue)
        {
            if (suppConfigList != null && suppConfigList.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
            {
                return value;
            }
            return legacyValue ?? string.Empty;
        }
    }
}
