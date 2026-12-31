using System.Text.Json.Serialization;

namespace BCommerce.AirlineService.CoreFares.Models
{
    /// <summary>
    /// The parts of a GetBooking answer only Import PNR reads (design doc §7k): passenger details, flights and fares. Read
    /// apart from <see cref="CoreFaresBooking"/> so the booking, ticketing and follow-up paths never depend on these fields.
    /// Dates are read as text and every amount is nullable, so one unexpected value never makes the answer unreadable.
    /// </summary>
    internal sealed class CoreFaresImportBooking
    {
        [JsonPropertyName("flightPassengerList")]
        public List<CoreFaresImportPassenger>? FlightPassengerList { get; init; }

        [JsonPropertyName("clientflightDetails")]
        public List<CoreFaresImportFlight>? ClientFlightDetails { get; init; }

        [JsonIgnore]
        public CoreFaresImportFlight? Flight => ClientFlightDetails?.FirstOrDefault();
    }

    internal sealed class CoreFaresImportPassenger
    {
        [JsonPropertyName("paxId")]
        public long PaxId { get; init; }

        [JsonPropertyName("title")]
        public string? Title { get; init; }

        [JsonPropertyName("firstName")]
        public string? FirstName { get; init; }

        [JsonPropertyName("lastName")]
        public string? LastName { get; init; }

        [JsonPropertyName("dob")]
        public string? Dob { get; init; }

        /// <summary>M or F.</summary>
        [JsonPropertyName("gender")]
        public string? Gender { get; init; }

        [JsonPropertyName("paxType")]
        public string? PaxType { get; init; }

        [JsonPropertyName("email")]
        public string? Email { get; init; }

        [JsonPropertyName("mobile")]
        public string? Mobile { get; init; }

        [JsonPropertyName("passportNumber")]
        public string? PassportNumber { get; init; }

        [JsonPropertyName("passengerNationality")]
        public string? PassengerNationality { get; init; }

        [JsonPropertyName("passportDOE")]
        public string? PassportDoe { get; init; }

        [JsonPropertyName("passportIssuedCountry")]
        public string? PassportIssuedCountry { get; init; }

        [JsonPropertyName("extraBaggage")]
        public List<CoreFaresImportExtra>? ExtraBaggage { get; init; }
    }

    /// <summary>A paid bag: its price is part of the booking's <c>totalFare</c> (supplier currency).</summary>
    internal sealed class CoreFaresImportExtra
    {
        [JsonPropertyName("price")]
        public decimal? Price { get; init; }
    }

    internal sealed class CoreFaresImportFlight
    {
        [JsonPropertyName("validatingCarrier")]
        public string? ValidatingCarrier { get; init; }

        [JsonPropertyName("totalFare")]
        public decimal? TotalFare { get; init; }

        [JsonPropertyName("airFlightSegments")]
        public List<CoreFaresImportSegment>? AirFlightSegments { get; init; }

        [JsonPropertyName("flightSegments")]
        public List<CoreFaresImportSegment>? FlightSegments { get; init; }

        [JsonIgnore]
        public List<CoreFaresImportSegment> Segments => (AirFlightSegments ?? FlightSegments ?? new List<CoreFaresImportSegment>()).Where(s => s != null).ToList();

        [JsonPropertyName("airCalculatedFlightFares")]
        public List<CoreFaresImportFare>? Fares { get; init; }
    }

    internal sealed class CoreFaresImportSegment
    {
        [JsonPropertyName("isReturn")]
        public bool? IsReturn { get; init; }

        [JsonPropertyName("origin")]
        public string? Origin { get; init; }

        [JsonPropertyName("destination")]
        public string? Destination { get; init; }

        [JsonPropertyName("departureDateTime")]
        public string? DepartureDateTime { get; init; }

        [JsonPropertyName("arrivalDateTime")]
        public string? ArrivalDateTime { get; init; }

        /// <summary>Minutes, as text (e.g. "120").</summary>
        [JsonPropertyName("journeyDuration")]
        public string? JourneyDuration { get; init; }

        [JsonPropertyName("flightNumber")]
        public string? FlightNumber { get; init; }

        [JsonPropertyName("marketingAirline")]
        public string? MarketingAirline { get; init; }

        [JsonPropertyName("operatingAirline")]
        public string? OperatingAirline { get; init; }

        [JsonPropertyName("equipmentType")]
        public string? EquipmentType { get; init; }

        [JsonPropertyName("bookingClass")]
        public string? BookingClass { get; init; }

        [JsonPropertyName("cabinClass")]
        public string? CabinClass { get; init; }

        [JsonPropertyName("departureTerminal")]
        public string? DepartureTerminal { get; init; }

        [JsonPropertyName("arrivalTerminal")]
        public string? ArrivalTerminal { get; init; }

        [JsonPropertyName("airlinePnr")]
        public string? AirlinePnr { get; init; }
    }

    /// <summary>Per passenger type, one passenger's base, tax and GST (supplier currency, <c>branchCurrency</c>).</summary>
    internal sealed class CoreFaresImportFare
    {
        [JsonPropertyName("singleAdtBaseFare")]
        public decimal? SingleAdtBaseFare { get; init; }

        [JsonPropertyName("singleAdtTax")]
        public decimal? SingleAdtTax { get; init; }

        [JsonPropertyName("singleAdtGST")]
        public decimal? SingleAdtGst { get; init; }

        [JsonPropertyName("singleChdBaseFare")]
        public decimal? SingleChdBaseFare { get; init; }

        [JsonPropertyName("singleChdTax")]
        public decimal? SingleChdTax { get; init; }

        [JsonPropertyName("singleChdGST")]
        public decimal? SingleChdGst { get; init; }

        [JsonPropertyName("singleInfBaseFare")]
        public decimal? SingleInfBaseFare { get; init; }

        [JsonPropertyName("singleInfTax")]
        public decimal? SingleInfTax { get; init; }

        [JsonPropertyName("singleInfGST")]
        public decimal? SingleInfGst { get; init; }

        [JsonPropertyName("branchCurrency")]
        public string? BranchCurrency { get; init; }
    }
}
