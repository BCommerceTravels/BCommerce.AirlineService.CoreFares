using BCommerce.AirlineService.CoreFares.Providers;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>An in-memory <see cref="ICoreFaresPreBookStore"/> with the Redis store's claim rule: a record is handed out once.</summary>
    internal sealed class FakePreBookStore : ICoreFaresPreBookStore
    {
        public Dictionary<string, CoreFaresPreBookRecord> Records { get; } = new();

        /// <summary>Simulates a Redis failure on save.</summary>
        public bool FailSaves { get; init; }

        public Task<bool> SaveAsync(string key, CoreFaresPreBookRecord record)
        {
            if (FailSaves)
            {
                return Task.FromResult(false);
            }

            Records[key] = record;
            return Task.FromResult(true);
        }

        public Task<CoreFaresPreBookRecord?> ClaimAsync(string key) =>
            Task.FromResult(Records.Remove(key, out var record) ? record : null);
    }
}
