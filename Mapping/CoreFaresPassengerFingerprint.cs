using System.Security.Cryptography;
using System.Text;
using BCommerce.AirlineService.CoreFares.Models;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// A SHA-256 fingerprint of WHO a PreBook was made for and WHICH extras it carries: passenger type, name, date of birth,
    /// document number and the extras' codes and segments, in passenger order. ConfirmBook books what PreBook was given, so
    /// the booking compares its own passenger list with the one BookSSR sent. Contact details are left out on purpose (the
    /// pax and payment pages may fill e-mail or phone differently); they do not change who is booked. Only the hash is
    /// stored, never the passenger data.
    /// </summary>
    internal static class CoreFaresPassengerFingerprint
    {
        private const char FieldSeparator = '|';
        private const char PassengerSeparator = '\n';

        public static string Of(IEnumerable<CoreFaresBookPassenger> passengers)
        {
            var text = new StringBuilder();
            foreach (var passenger in passengers)
            {
                text.Append(Normal(passenger.PaxType)).Append(FieldSeparator)
                    .Append(Normal(passenger.FirstName)).Append(FieldSeparator)
                    .Append(Normal(passenger.LastName)).Append(FieldSeparator)
                    .Append(Normal(passenger.Dob)).Append(FieldSeparator)
                    .Append(Normal(passenger.PassportNumber ?? passenger.DocumentNumber)).Append(FieldSeparator)
                    .Append(Extras(passenger.Ancillaries))
                    .Append(PassengerSeparator);
            }

            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        }

        private static string Extras(List<CoreFaresAncillary>? extras) => string.Join(FieldSeparator,
            (extras ?? new List<CoreFaresAncillary>())
                .Select(extra => $"{Normal(extra.ProductCode)}@{extra.SegmentIndex}")
                .OrderBy(extra => extra, StringComparer.Ordinal));

        private static string Normal(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();
    }
}
