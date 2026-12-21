using BCommerce.Shared;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <summary>
    /// A PreBook price change taken into the session fare without calling CoreFares again (design doc §7j). The Airline API uses it
    /// only after BookSSR answered <c>PriceChanged</c>, then prices the fare again itself and sends BookSSR again.
    /// </summary>
    public interface ICoreFaresPreBookPriceChange
    {
        /// <summary>
        /// Spreads the new total BookSSR's PreBook reported (kept once, for this session and fare) equally over every passenger's
        /// supplier base fare on <paramref name="fare"/>, and makes it the fare the next PreBook is compared with. False (fare
        /// unchanged) when no new total is waiting (expired, already used, or none kept) or it cannot be spread.
        /// </summary>
        Task<bool> ApplyPreBookPriceChangeAsync(SearchResult fare);
    }
}
