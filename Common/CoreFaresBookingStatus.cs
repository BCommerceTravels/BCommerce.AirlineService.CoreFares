namespace BCommerce.AirlineService.CoreFares.Common
{
    /// <summary>Where a CoreFares booking status leaves a hold (CoreFares "Booking Status" page).</summary>
    internal enum CoreFaresBookingPhase
    {
        /// <summary>A status CoreFares does not document: the outcome is unknown.</summary>
        Unrecognised,

        /// <summary>BookingInProcess, Pending, TicketInProcess: still moving; followed up later.</summary>
        InProgress,

        /// <summary>Booked: seats reserved, PNR created, not ticketed.</summary>
        Held,

        /// <summary>Ticketed: tickets exist (a hold must never end here).</summary>
        Ticketed,

        /// <summary>UnConfirmed, Failed, Cancelled: not booked.</summary>
        NotBooked
    }

    internal static class CoreFaresBookingStatus
    {
        private static readonly IReadOnlyDictionary<string, CoreFaresBookingPhase> Phases =
            new Dictionary<string, CoreFaresBookingPhase>(StringComparer.OrdinalIgnoreCase)
            {
                ["BookingInProcess"] = CoreFaresBookingPhase.InProgress,
                ["Pending"] = CoreFaresBookingPhase.InProgress,
                ["TicketInProcess"] = CoreFaresBookingPhase.InProgress,
                ["Booked"] = CoreFaresBookingPhase.Held,
                ["Ticketed"] = CoreFaresBookingPhase.Ticketed,
                ["UnConfirmed"] = CoreFaresBookingPhase.NotBooked,
                ["Failed"] = CoreFaresBookingPhase.NotBooked,
                [Cancelled] = CoreFaresBookingPhase.NotBooked
            };

        internal const string Cancelled = "Cancelled";

        public static CoreFaresBookingPhase PhaseOf(string? status) =>
            status != null && Phases.TryGetValue(status.Trim(), out var phase) ? phase : CoreFaresBookingPhase.Unrecognised;

        /// <summary>The one status that proves a release: CoreFares no longer holds the seats.</summary>
        public static bool IsCancelled(string? status) => string.Equals(status?.Trim(), Cancelled, StringComparison.OrdinalIgnoreCase);
    }
}
