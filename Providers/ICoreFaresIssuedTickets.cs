using BCommerce.Shared.Models;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <summary>
    /// The tickets a CoreFares LCC booking was issued with at Book (design doc §7i): read from that booking's own GetBooking answer,
    /// so Pay Now saves them with no Ticket call.
    /// </summary>
    public interface ICoreFaresIssuedTickets
    {
        /// <summary>The numbered tickets, one per passenger, of the last Booking; null when it issued none.</summary>
        Ticket[]? IssuedTickets { get; }
    }
}
