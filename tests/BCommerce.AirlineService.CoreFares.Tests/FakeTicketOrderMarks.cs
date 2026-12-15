using BCommerce.AirlineService.CoreFares.Providers;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>An in-memory <see cref="ICoreFaresTicketOrderMarks"/>; can simulate a store that cannot be read or written.</summary>
    internal sealed class FakeTicketOrderMarks : ICoreFaresTicketOrderMarks
    {
        public HashSet<long> Marked { get; } = new();

        /// <summary>Simulates a Redis failure on read (the answer is "not known").</summary>
        public bool FailReads { get; init; }

        /// <summary>Simulates a Redis failure on write.</summary>
        public bool FailWrites { get; init; }

        public Task<bool?> IsMarkedAsync(long bookingId) => Task.FromResult<bool?>(FailReads ? null : Marked.Contains(bookingId));

        public Task<bool> MarkAsync(long bookingId)
        {
            if (FailWrites)
            {
                return Task.FromResult(false);
            }

            Marked.Add(bookingId);
            return Task.FromResult(true);
        }

        public Task ForgetAsync(long bookingId)
        {
            Marked.Remove(bookingId);
            return Task.CompletedTask;
        }
    }
}
