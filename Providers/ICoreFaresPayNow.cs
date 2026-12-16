using BCommerce.Shared.Models;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <summary>
    /// Pay Now of a CoreFares LCC fare (design doc §7i). CoreFares tickets an LCC fare at Book itself, so Booking books one only
    /// when the Airline API's Pay Now has said it holds the money for it; the tickets of that booking come back from its own
    /// GetBooking answer, so Pay Now saves them with no Ticket call.
    /// </summary>
    public interface ICoreFaresPayNow
    {
        /// <summary>
        /// Lets the NEXT Booking call book an LCC fare (which CoreFares tickets at once). Only Pay Now calls this, after the money
        /// is held. It is used up by that one Booking call; without it an LCC fare is refused before anything is sent, whatever
        /// the itinerary says (its IsLCC is filled from search on every path, Hold included).
        /// </summary>
        void AllowTicketAtBooking();

        /// <summary>The numbered tickets, one per passenger, of the last Booking; null when it issued none.</summary>
        Ticket[]? IssuedTickets { get; }
    }
}
