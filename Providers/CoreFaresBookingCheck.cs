using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Models;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <summary>Where one GetBooking leaves a CoreFares booking, for the Airline API's follow-up (design doc §7h).</summary>
    public enum CoreFaresBookingState
    {
        /// <summary>Not read (no answer, unreadable, no booking id or supplier configuration) or a status CoreFares does not document.</summary>
        Unknown,

        /// <summary>BookingInProcess, Pending, TicketInProcess: still being confirmed.</summary>
        Pending,

        /// <summary>Booked: held, not ticketed.</summary>
        Booked,

        /// <summary>Ticketed.</summary>
        Ticketed,

        /// <summary>UnConfirmed or Failed: nothing booked.</summary>
        NotBooked,

        /// <summary>Cancelled.</summary>
        Cancelled
    }

    /// <param name="Pnr">The airline PNR CoreFares shows (or its own reference), when it shows one.</param>
    /// <param name="Status">CoreFares' own status text, for logs and history.</param>
    public sealed record CoreFaresBookingCheck(CoreFaresBookingState State, string? Pnr, string Status)
    {
        public static readonly CoreFaresBookingCheck Unknown = new(CoreFaresBookingState.Unknown, null, string.Empty);

        internal static CoreFaresBookingCheck Of(CoreFaresBooking? booking)
        {
            if (booking?.Flight == null)
            {
                return Unknown;
            }

            string status = booking.Flight.Status?.Trim() ?? string.Empty;
            var state = CoreFaresBookingStatus.PhaseOf(status) switch
            {
                CoreFaresBookingPhase.InProgress => CoreFaresBookingState.Pending,
                CoreFaresBookingPhase.Held => CoreFaresBookingState.Booked,
                CoreFaresBookingPhase.Ticketed => CoreFaresBookingState.Ticketed,
                CoreFaresBookingPhase.NotBooked when CoreFaresBookingStatus.IsCancelled(status) => CoreFaresBookingState.Cancelled,
                CoreFaresBookingPhase.NotBooked => CoreFaresBookingState.NotBooked,
                _ => CoreFaresBookingState.Unknown
            };
            return new CoreFaresBookingCheck(state, CoreFaresBookingMapper.PnrOf(booking), status);
        }
    }
}
