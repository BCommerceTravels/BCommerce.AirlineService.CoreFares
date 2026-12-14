using System.Globalization;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;
using BCommerce.Shared.Models;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// Builds CoreFares' <c>flightPassengerList</c> from the itinerary passengers and checks it against Validate's
    /// <c>bookingRequirement</c> BEFORE anything is sent. Problems name the passenger by position and the missing field
    /// only: never a name, document number, e-mail or phone.
    ///
    /// Extras: the UI sends a chosen bag as its code repeated per segment (<c>BaggageCode</c>, comma separated). Each DISTINCT
    /// code is looked up in what Validate offered, and every offered item with that code is sent with Validate's price (never
    /// the client's). A code Validate did not offer, or any extra on an infant, refuses the booking before any call.
    /// </summary>
    internal static class CoreFaresPassengerMapper
    {
        private const string DateFormat = "yyyy-MM-dd";
        private const string Male = "M";
        private const string Female = "F";
        private const string Adult = "ADT";
        private const string Child = "CHD";
        private const string Infant = "INF";
        private const string NationalIdDocType = "I";
        private const string NationalIdDocumentName = "NationalId";
        private const string PassportRequirement = "Passport";
        private const string PassportWithIssueDateRequirement = "PassportWithIssueDate";
        private const int CountryCodeLength = 2;
        private const string ProblemSeparator = " ";
        private const char CodeSeparator = ',';

        private static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Mr"] = "Mr",
            ["Mrs"] = "Mrs",
            ["Ms"] = "Ms",
            ["Miss"] = "Miss",
            ["Mstr"] = "Mstr",
            ["Master"] = "Mstr"
        };

        /// <summary>
        /// The passengers to send, with their chosen extras taken from <paramref name="offered"/>; null with
        /// <paramref name="problem"/> set when something required is missing or an extra cannot be sent.
        /// </summary>
        public static List<CoreFaresBookPassenger>? Map(FlightPassenger[]? passengers, IReadOnlyCollection<string> bookingRequirement,
            IReadOnlyList<CoreFaresAncillary> offered, out string problem)
        {
            if (passengers == null || passengers.Length == 0)
            {
                problem = "No passengers were supplied.";
                return null;
            }

            var requirement = new Requirement(
                bookingRequirement.Contains(PassportRequirement, StringComparer.OrdinalIgnoreCase)
                    || bookingRequirement.Contains(PassportWithIssueDateRequirement, StringComparer.OrdinalIgnoreCase),
                bookingRequirement.Contains(PassportWithIssueDateRequirement, StringComparer.OrdinalIgnoreCase));
            var lead = passengers.FirstOrDefault(p => p.IsLeadPax) ?? passengers[0];

            var problems = passengers.SelectMany((passenger, index) => Problems(passenger, index + 1, requirement)
                .Concat(ExtraProblems(passenger, index + 1, offered))).ToList();
            if (problems.Count > 0)
            {
                problem = string.Join(ProblemSeparator, problems);
                return null;
            }

            problem = string.Empty;
            return passengers.Select(passenger => ToCoreFares(passenger, lead, offered)).ToList();
        }

        /// <summary>The distinct extra codes the passenger chose (<c>BaggageCode</c>, else <c>BaggageType</c>).</summary>
        internal static IReadOnlyList<string> ChosenCodes(FlightPassenger passenger)
        {
            string? list = string.IsNullOrWhiteSpace(passenger.BaggageCode) ? passenger.BaggageType : passenger.BaggageCode;
            return (list ?? string.Empty).Split(CodeSeparator)
                .Select(code => code.Trim())
                .Where(code => code.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static IEnumerable<string> ExtraProblems(FlightPassenger passenger, int position, IReadOnlyList<CoreFaresAncillary> offered)
        {
            var codes = ChosenCodes(passenger);
            if (codes.Count == 0)
            {
                yield break;
            }

            string who = Who(position);
            if (passenger.Type == PassengerType.Infant)
            {
                yield return $"{who} extras cannot be added for an infant.";
                yield break;
            }

            if (codes.Any(code => !OfferedWith(code, offered).Any()))
            {
                yield return $"{who} a chosen extra is no longer offered for this fare. Please price the flight again.";
            }
        }

        private static IEnumerable<CoreFaresAncillary> OfferedWith(string code, IReadOnlyList<CoreFaresAncillary> offered) =>
            offered.Where(item => string.Equals(item.ProductCode?.Trim(), code, StringComparison.OrdinalIgnoreCase));

        /// <summary>Every offered item of each chosen code, as Validate gave it (null when none, so the field is left out).</summary>
        private static List<CoreFaresAncillary>? ChosenExtras(FlightPassenger passenger, IReadOnlyList<CoreFaresAncillary> offered)
        {
            var extras = ChosenCodes(passenger).SelectMany(code => OfferedWith(code, offered))
                .Select(item => new CoreFaresAncillary
                {
                    SegmentIndex = item.SegmentIndex,
                    ProductCode = item.ProductCode?.Trim(),
                    ProductName = item.ProductName,
                    Price = item.Price
                })
                .ToList();
            return extras.Count == 0 ? null : extras;
        }

        private static IEnumerable<string> Problems(FlightPassenger passenger, int position, Requirement requirement)
        {
            string who = Who(position);
            if (string.IsNullOrWhiteSpace(passenger.FirstName)) yield return $"{who} first name is required.";
            if (string.IsNullOrWhiteSpace(passenger.LastName)) yield return $"{who} last name is required.";
            if (passenger.DateOfBirth == default) yield return $"{who} date of birth is required.";
            if (GenderCode(passenger.Gender) == null) yield return $"{who} gender is required.";
            if (CountryCode(passenger.Nationality) == null) yield return $"{who} nationality is required.";
            if (!requirement.Passport)
            {
                yield break;
            }

            foreach (var problem in PassportProblems(passenger, who, requirement.IssueDate))
            {
                yield return problem;
            }
        }

        private static IEnumerable<string> PassportProblems(FlightPassenger passenger, string who, bool issueDate)
        {
            if (IsNationalId(passenger)) yield return $"{who} a passport is required for this fare (an identity card is not accepted).";
            if (string.IsNullOrWhiteSpace(passenger.PassportNo)) yield return $"{who} passport number is required.";
            if (passenger.PassportExpiry == default) yield return $"{who} passport expiry date is required.";
            if (CountryCode(passenger.Country) == null) yield return $"{who} passport issuing country is required.";
            if (issueDate && passenger.DateOfIssuence == default) yield return $"{who} passport issue date is required.";
        }

        private static CoreFaresBookPassenger ToCoreFares(FlightPassenger passenger, FlightPassenger lead, IReadOnlyList<CoreFaresAncillary> offered)
        {
            bool hasDocument = !string.IsNullOrWhiteSpace(passenger.PassportNo);
            bool nationalId = hasDocument && IsNationalId(passenger);
            bool passport = hasDocument && !nationalId;
            return new CoreFaresBookPassenger
            {
                Title = passenger.Title != null && Titles.TryGetValue(passenger.Title.Trim().TrimEnd('.'), out var title) ? title : null,
                FirstName = passenger.FirstName.Trim(),
                LastName = passenger.LastName.Trim(),
                Email = NonEmpty(passenger.Email) ?? NonEmpty(lead.Email),
                Dob = Date(passenger.DateOfBirth),
                Gender = GenderCode(passenger.Gender),
                FfNumber = NonEmpty(passenger.FFNumber),
                PaxType = PaxType(passenger.Type),
                Mobile = Digits(passenger.CellPhone) ?? Digits(lead.CellPhone),
                PassengerNationality = CountryCode(passenger.Nationality),
                PassportNumber = passport ? passenger.PassportNo.Trim() : null,
                PassportDoe = passport ? Date(passenger.PassportExpiry) : null,
                PassportDoi = passport ? Date(passenger.DateOfIssuence) : null,
                PassportIssuedCountry = passport ? CountryCode(passenger.Country) : null,
                DocumentName = nationalId ? NationalIdDocumentName : null,
                DocumentNumber = nationalId ? passenger.PassportNo.Trim() : null,
                DocumentExpiry = nationalId ? Date(passenger.PassportExpiry) : null,
                Ancillaries = ChosenExtras(passenger, offered)
            };
        }

        /// <summary>
        /// TicketOrder's passport entry for one traveller CoreFares still needs a passport for (design doc §7g), or <c>null</c>
        /// with <paramref name="problem"/> naming what is missing (no PII in the text).
        /// </summary>
        internal static CoreFaresPassportDetail? PassportAtTicketing(FlightPassenger passenger, long paxId, int position, out string problem)
        {
            problem = string.Join(" ", PassportProblems(passenger, Who(position), issueDate: false));
            if (problem.Length > 0)
            {
                return null;
            }

            return new CoreFaresPassportDetail
            {
                PaxId = paxId,
                PassportNumber = passenger.PassportNo.Trim(),
                PassportDoe = Date(passenger.PassportExpiry),
                PassportDoi = Date(passenger.DateOfIssuence),
                PassportIssuedCountry = CountryCode(passenger.Country)
            };
        }

        private static string Who(int position) => $"Passenger {position}:";

        /// <summary>CoreFares' pax type of a traveller (ADT for Adult and Senior, CHD, INF).</summary>
        internal static string PaxTypeOf(PassengerType type) => PaxType(type);

        private static bool IsNationalId(FlightPassenger passenger) =>
            string.Equals(passenger.DocType?.Trim(), NationalIdDocType, StringComparison.OrdinalIgnoreCase);

        private static string PaxType(PassengerType type) => type switch
        {
            PassengerType.Child => Child,
            PassengerType.Infant => Infant,
            _ => Adult // Adult and Senior
        };

        private static string? GenderCode(Gender gender) => gender switch
        {
            Gender.Male => Male,
            Gender.Female => Female,
            _ => null
        };

        private static string? CountryCode(Country? country)
        {
            string? code = country?.CountryCode?.Trim();
            return code is { Length: CountryCodeLength } ? code.ToUpperInvariant() : null;
        }

        private static string? Date(DateTime value) => value == default ? null : value.ToString(DateFormat, CultureInfo.InvariantCulture);

        private static string? Digits(string? phone)
        {
            string digits = new((phone ?? string.Empty).Where(char.IsDigit).ToArray());
            return digits.Length == 0 ? null : digits;
        }

        private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private sealed record Requirement(bool Passport, bool IssueDate);
    }
}
