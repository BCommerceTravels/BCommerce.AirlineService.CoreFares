using System.Text.Json.Serialization;

namespace BCommerce.AirlineService.CoreFares.Models
{
    /// <summary>Body of <c>POST /Air/Book</c> and <c>POST /Air/PreBook</c> (the same shape).</summary>
    internal sealed class CoreFaresBookRequest
    {
        [JsonPropertyName("searchIdentifier")]
        public string? SearchIdentifier { get; init; }

        [JsonPropertyName("flightOptionId")]
        public long FlightOptionId { get; init; }

        /// <summary>The selected branded fare family (FareOffers tier); null for the searched fare (sent as null, as documented).</summary>
        [JsonPropertyName("brandId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? BrandId { get; init; }

        [JsonPropertyName("flightPassengerList")]
        public List<CoreFaresBookPassenger> FlightPassengerList { get; init; } = new();
    }

    /// <summary>One traveller of a Book / PreBook request. Optional values are left out when empty.</summary>
    internal sealed class CoreFaresBookPassenger
    {
        [JsonPropertyName("title")]
        public string? Title { get; init; }

        [JsonPropertyName("firstName")]
        public string? FirstName { get; init; }

        [JsonPropertyName("lastName")]
        public string? LastName { get; init; }

        [JsonPropertyName("email")]
        public string? Email { get; init; }

        /// <summary>yyyy-MM-dd.</summary>
        [JsonPropertyName("dob")]
        public string? Dob { get; init; }

        /// <summary>M or F.</summary>
        [JsonPropertyName("gender")]
        public string? Gender { get; init; }

        [JsonPropertyName("ffNumber")]
        public string? FfNumber { get; init; }

        /// <summary>ADT, CHD or INF.</summary>
        [JsonPropertyName("paxType")]
        public string? PaxType { get; init; }

        [JsonPropertyName("mobile")]
        public string? Mobile { get; init; }

        /// <summary>Two-letter country code.</summary>
        [JsonPropertyName("passengerNationality")]
        public string? PassengerNationality { get; init; }

        [JsonPropertyName("passportNumber")]
        public string? PassportNumber { get; init; }

        [JsonPropertyName("passportDOI")]
        public string? PassportDoi { get; init; }

        [JsonPropertyName("passportDOE")]
        public string? PassportDoe { get; init; }

        [JsonPropertyName("passportIssuedCountry")]
        public string? PassportIssuedCountry { get; init; }

        /// <summary>A non-passport identity document (never sent together with passport fields).</summary>
        [JsonPropertyName("documentName")]
        public string? DocumentName { get; init; }

        [JsonPropertyName("documentNumber")]
        public string? DocumentNumber { get; init; }

        [JsonPropertyName("documentExpiry")]
        public string? DocumentExpiry { get; init; }

        /// <summary>The paid extras chosen for this traveller, as Validate offered them (left out when none).</summary>
        [JsonPropertyName("ancilliaries")]
        public List<CoreFaresAncillary>? Ancillaries { get; init; }
    }

    /// <summary>Body of <c>POST /Air/ConfirmBook</c>.</summary>
    internal sealed class CoreFaresConfirmBookRequest
    {
        [JsonPropertyName("confirmToken")]
        public string? ConfirmToken { get; init; }
    }

    /// <summary><c>result</c> of PreBook.</summary>
    internal sealed class CoreFaresPreBookResult
    {
        [JsonPropertyName("confirmToken")]
        public string? ConfirmToken { get; init; }

        /// <summary>The documented name of PreBook's total; live staging sends <see cref="TotalFare"/> instead (2026-12-21).</summary>
        [JsonPropertyName("updatedTotalFare")]
        public decimal? UpdatedTotalFare { get; init; }

        /// <summary>PreBook's total as live staging sends it, extras included (design doc §7j).</summary>
        [JsonPropertyName("totalFare")]
        public decimal? TotalFare { get; init; }

        [JsonPropertyName("isPriceChange")]
        public bool IsPriceChange { get; init; }

        /// <summary>The total PreBook priced (supplier currency, extras included), under either name; null when not sent.</summary>
        [JsonIgnore]
        public decimal? ReportedTotal => TotalFare ?? UpdatedTotalFare;
    }

    /// <summary>
    /// The booking object of Book, ConfirmBook and GetBooking. The doc spells the details list both
    /// <c>clientflightDetails</c> and <c>clientFlightDetails</c>; reading is case-insensitive.
    /// </summary>
    internal sealed class CoreFaresBooking
    {
        [JsonPropertyName("flightPassengerList")]
        public List<CoreFaresBookedPassenger>? FlightPassengerList { get; init; }

        [JsonPropertyName("clientflightDetails")]
        public List<CoreFaresBookedFlight>? ClientFlightDetails { get; init; }

        [JsonPropertyName("errorMessage")]
        public string? ErrorMessage { get; init; }

        [JsonPropertyName("errorDetails")]
        public string? ErrorDetails { get; init; }

        /// <summary>The first details entry (one per booking in every sample).</summary>
        [JsonIgnore]
        public CoreFaresBookedFlight? Flight => ClientFlightDetails?.FirstOrDefault();

        /// <summary>CoreFares' booking id (the handle of GetBooking, TicketOrder and Cancel): the same on every passenger.</summary>
        [JsonIgnore]
        public long BookingId => FlightPassengerList?.Select(p => p.BookingId).FirstOrDefault(id => id > 0) ?? 0;

        /// <summary>CoreFares' reference (<c>CFR…</c>).</summary>
        [JsonIgnore]
        public string? ReferenceNumber => FlightPassengerList?.Select(p => p.ReferenceNumber).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r));
    }

    internal sealed class CoreFaresBookedPassenger
    {
        [JsonPropertyName("bookingId")]
        public long BookingId { get; init; }

        [JsonPropertyName("referenceNumber")]
        public string? ReferenceNumber { get; init; }

        [JsonPropertyName("paxId")]
        public long PaxId { get; init; }

        [JsonPropertyName("firstName")]
        public string? FirstName { get; init; }

        [JsonPropertyName("lastName")]
        public string? LastName { get; init; }

        /// <summary>ADT, CHD or INF.</summary>
        [JsonPropertyName("paxType")]
        public string? PaxType { get; init; }

        /// <summary>Set when the passport was given at Book (then TicketOrder need not send it again).</summary>
        [JsonPropertyName("passportNumber")]
        public string? PassportNumber { get; init; }

        /// <summary>Filled only once the booking is Ticketed.</summary>
        [JsonPropertyName("tickets")]
        public List<CoreFaresTicket>? Tickets { get; init; }

        /// <summary>The paid (extra) baggage booked for this passenger, one entry per flight in segment order (no segment id).</summary>
        [JsonPropertyName("extraBaggage")]
        public List<CoreFaresExtraBaggage>? ExtraBaggage { get; init; }
    }

    /// <summary>One paid baggage entry of a booked passenger. <c>price</c> is not read: the amount was priced and charged before Book.</summary>
    internal sealed class CoreFaresExtraBaggage
    {
        [JsonPropertyName("quantity")]
        public decimal? Quantity { get; init; }

        [JsonPropertyName("baggageUnit")]
        public string? BaggageUnit { get; init; }
    }

    /// <summary>Body of <c>POST /Air/TicketOrder</c>. <c>priceChangeAcceptance</c> is never sent: a new fare is never accepted automatically.</summary>
    internal sealed class CoreFaresTicketOrderRequest
    {
        [JsonPropertyName("bookingId")]
        public long BookingId { get; init; }

        /// <summary>Every passenger's passport, by CoreFares paxId (always sent, owner 2026-12-15).</summary>
        [JsonPropertyName("passengerPassportDetails")]
        public List<CoreFaresPassportDetail>? PassengerPassportDetails { get; init; }
    }

    internal sealed class CoreFaresPassportDetail
    {
        [JsonPropertyName("paxId")]
        public long PaxId { get; init; }

        [JsonPropertyName("passportNumber")]
        public string? PassportNumber { get; init; }

        [JsonPropertyName("passportDOI")]
        public string? PassportDoi { get; init; }

        [JsonPropertyName("passportDOE")]
        public string? PassportDoe { get; init; }

        [JsonPropertyName("passportIssuedCountry")]
        public string? PassportIssuedCountry { get; init; }
    }

    internal sealed class CoreFaresTicket
    {
        [JsonPropertyName("ticketNumber")]
        public string? TicketNumber { get; init; }
    }

    internal sealed class CoreFaresBookedFlight
    {
        /// <summary>BookingInProcess, Pending, Booked, TicketInProcess, Ticketed, UnConfirmed, Failed, Cancelled.</summary>
        [JsonPropertyName("status")]
        public string? Status { get; init; }

        [JsonPropertyName("pnr")]
        public string? Pnr { get; init; }

        [JsonPropertyName("validatingCarrier")]
        public string? ValidatingCarrier { get; init; }

        [JsonPropertyName("totalFare")]
        public decimal? TotalFare { get; init; }

        [JsonPropertyName("isPriceChange")]
        public bool IsPriceChange { get; init; }

        [JsonPropertyName("isLCC")]
        public bool? IsLcc { get; init; }

        /// <summary>
        /// The hold lasts until this time (no timezone documented). Read as text so an unexpected format never makes a real
        /// booking unreadable; see <see cref="TicketTimeLimit"/>.
        /// </summary>
        [JsonPropertyName("tktTimeLimit")]
        public string? TktTimeLimit { get; init; }

        /// <summary><see cref="TktTimeLimit"/> as sent (no timezone conversion); null when absent or not a date.</summary>
        [JsonIgnore]
        public DateTime? TicketTimeLimit =>
            DateTime.TryParse(TktTimeLimit, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var limit)
                ? limit
                : null;

        [JsonPropertyName("airFlightSegments")]
        public List<CoreFaresBookedSegment>? AirFlightSegments { get; init; }

        /// <summary>The name the Book and ConfirmBook samples use instead of <c>airFlightSegments</c>.</summary>
        [JsonPropertyName("flightSegments")]
        public List<CoreFaresBookedSegment>? FlightSegments { get; init; }

        [JsonIgnore]
        public IEnumerable<CoreFaresBookedSegment> Segments => AirFlightSegments ?? FlightSegments ?? new List<CoreFaresBookedSegment>();

        /// <summary>The baggage CoreFares booked, per flight (city pair) and pax type: what a Ticketed booking is saved with.</summary>
        [JsonPropertyName("airBaggageDetails")]
        public List<CoreFaresBaggage>? AirBaggageDetails { get; init; }
    }

    internal sealed class CoreFaresBookedSegment
    {
        [JsonPropertyName("airlinePnr")]
        public string? AirlinePnr { get; init; }
    }
}
