using System.Globalization;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;
using BCommerce.Shared.Models;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>The platform's <see cref="BookingResponse"/> for a CoreFares booking outcome.</summary>
    internal static class CoreFaresBookingMapper
    {
        /// <summary><c>BookingStatusId</c> of a held (on-hold, not ticketed) booking, as every held supplier sets it.</summary>
        internal const int HoldBookingStatusId = 1;

        /// <summary>
        /// A held booking: PNR = CoreFares' pnr, else the first airline PNR, else the CoreFares reference;
        /// SupplierLocatorCode = CoreFares bookingId (the handle of GetBooking, TicketOrder, Cancel);
        /// TicketAdvisory = the CoreFares reference (CFR…); LastTicketDate = tktTimeLimit as sent; PtcDetail and each passenger's
        /// CabinBaggage = the baggage GetBooking booked (<see cref="CoreFaresTicketMapper.BookedBaggageRows"/>), never search's.
        /// </summary>
        public static BookingResponse Held(FlightItinerary itinerary, CoreFaresBooking booking)
        {
            var flight = booking.Flight!;
            string bookingId = booking.BookingId.ToString(CultureInfo.InvariantCulture);
            string reference = booking.ReferenceNumber?.Trim() ?? string.Empty;
            string pnr = PnrOf(booking) ?? bookingId;

            itinerary.PNR = pnr;
            itinerary.SupplierLocatorCode = bookingId;
            itinerary.TicketAdvisory = reference;
            itinerary.BookingStatusId = HoldBookingStatusId;
            if (flight.TicketTimeLimit is { } ticketTimeLimit)
            {
                itinerary.LastTicketDate = ticketTimeLimit;
            }

            return new BookingResponse
            {
                Status = BookingResponseStatus.Successful,
                PNR = pnr,
                ConfirmationNo = reference,
                ProdType = ProductType.Flight,
                FlightItinerary = itinerary,
                PtcDetail = CoreFaresTicketMapper.BookedBaggageRows(itinerary, booking)
            };
        }

        /// <summary>
        /// CoreFares has the booking but its GetBooking still shows it being confirmed: <see cref="BookingResponseStatus.NoStatus"/> (to
        /// the Airline API an unknown outcome; the API saves it InProgress) with the same references as <see cref="Held"/>, so the
        /// API's follow-up job can read the booking by SupplierLocatorCode (design doc §7h).
        /// </summary>
        internal const string PendingMessagePrefix = "CoreFares is still confirming this booking";

        public static BookingResponse Pending(FlightItinerary itinerary, CoreFaresBooking booking)
        {
            string bookingId = booking.BookingId.ToString(CultureInfo.InvariantCulture);
            string reference = booking.ReferenceNumber?.Trim() ?? string.Empty;
            string pnr = PnrOf(booking) ?? bookingId;

            itinerary.PNR = pnr;
            itinerary.SupplierLocatorCode = bookingId;
            itinerary.TicketAdvisory = reference;

            return new BookingResponse
            {
                Status = BookingResponseStatus.NoStatus,
                PNR = pnr,
                ConfirmationNo = reference,
                Error = $"{PendingMessagePrefix} (reference {reference}). It is saved as In Progress and updated automatically; please do not book it again.",
                ProdType = ProductType.Flight,
                FlightItinerary = itinerary,
                PtcDetail = CoreFaresTicketMapper.BookedBaggageRows(itinerary, booking)
            };
        }

        /// <summary>
        /// An LCC booking CoreFares ticketed at booking (design doc §7i): Successful with the same references as <see cref="Held"/>
        /// (no hold status, no ticket time limit). The tickets come from the same GetBooking answer (CoreFaresProvider.IssuedTickets): no Ticket call.
        /// </summary>
        public static BookingResponse Issued(FlightItinerary itinerary, CoreFaresBooking booking)
        {
            string bookingId = booking.BookingId.ToString(CultureInfo.InvariantCulture);
            string reference = booking.ReferenceNumber?.Trim() ?? string.Empty;
            string pnr = PnrOf(booking) ?? bookingId;

            itinerary.PNR = pnr;
            itinerary.SupplierLocatorCode = bookingId;
            itinerary.TicketAdvisory = reference;

            return new BookingResponse
            {
                Status = BookingResponseStatus.Successful,
                PNR = pnr,
                ConfirmationNo = reference,
                ProdType = ProductType.Flight,
                FlightItinerary = itinerary
            };
        }

        /// <summary>BookSSR's PreBook succeeded: the itinerary is answered unchanged (the API prices it again and compares).</summary>
        public static BookingResponse PreBooked(FlightItinerary itinerary) => new()
        {
            Status = BookingResponseStatus.Successful,
            ProdType = ProductType.Flight,
            FlightItinerary = itinerary
        };

        /// <summary>
        /// BookSSR's PreBook reported a new price and nothing was kept for the booking (doc §7j): the Airline API prices the new fare
        /// and asks the agent. An API that does not know §7j shows <paramref name="message"/> as the error, as before.
        /// </summary>
        public static BookingResponse PriceChanged(FlightItinerary itinerary, string message) => new()
        {
            Status = BookingResponseStatus.PriceChanged,
            Error = message,
            ProdType = ProductType.Flight,
            FlightItinerary = itinerary
        };

        /// <summary>Proven that nothing was booked; <paramref name="message"/> is what the agent sees.</summary>
        public static BookingResponse NotBooked(FlightItinerary? itinerary, string message) => new()
        {
            Status = BookingResponseStatus.Failed,
            Error = message,
            ProdType = ProductType.Flight,
            FlightItinerary = itinerary
        };

        /// <summary>The booking's PNR: CoreFares' pnr, else the first airline PNR, else the CoreFares reference; null when none is sent.</summary>
        internal static string? PnrOf(CoreFaresBooking booking) =>
            FirstNonEmpty(booking.Flight?.Pnr, booking.Flight?.Segments.Select(segment => segment.AirlinePnr).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)),
                booking.ReferenceNumber);

        private static string? FirstNonEmpty(params string?[] values) =>
            values.Select(value => value?.Trim()).FirstOrDefault(value => !string.IsNullOrEmpty(value));
    }
}
