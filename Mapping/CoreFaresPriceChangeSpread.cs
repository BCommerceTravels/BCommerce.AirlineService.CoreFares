using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.Shared;
using BCommerce.Shared.Models;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// A PreBook price change spread over the session fare (owner design, doc §7j): the difference between PreBook's new fare
    /// total and the confirmed one, in the supplier currency, is added equally to EVERY passenger's base fare (adult, child and
    /// infant alike). Each share is cut to <see cref="CoreFaresConstants.PriceSpreadUnit"/>; what is left over goes to the first
    /// row, so the rows add up to the new total exactly. Only the supplier-currency amounts change (the rows' <c>SupBaseFare</c> /
    /// <c>SupplierFare</c> and the price's supplier fields); taxes are not touched, and the Airline API prices the fare again from
    /// them (ROE, markup, discount, VAT), which rewrites every agency-currency amount.
    /// </summary>
    internal static class CoreFaresPriceChangeSpread
    {
        /// <summary>
        /// Adds <paramref name="newFareTotal"/> − <paramref name="currentFareTotal"/> to the fare's supplier base amounts. False
        /// (nothing changed) when there are no passengers, or a passenger's base fare would go below zero.
        /// </summary>
        public static bool TryApply(SearchResult fare, decimal currentFareTotal, decimal newFareTotal, out string reason)
        {
            var rows = fare.FareBreakdown?.Where(row => row != null && row.PassengerCount > 0).ToList() ?? new List<Fare>();
            int passengers = rows.Sum(row => row.PassengerCount);
            if (passengers == 0)
            {
                reason = "the fare has no passenger rows";
                return false;
            }

            decimal difference = newFareTotal - currentFareTotal;
            decimal share = Math.Truncate(difference / passengers / CoreFaresConstants.PriceSpreadUnit) * CoreFaresConstants.PriceSpreadUnit;
            decimal remainder = difference - share * passengers;
            var added = rows.Select((row, index) => share * row.PassengerCount + (index == 0 ? remainder : 0m)).ToList();
            if (rows.Where((row, index) => (decimal)row.SupBaseFare + added[index] < 0m).Any())
            {
                reason = $"a share of {difference} over {passengers} passengers would make a base fare negative";
                return false;
            }

            for (int index = 0; index < rows.Count; index++)
            {
                rows[index].SupBaseFare += (double)added[index];
                rows[index].SupplierFare += (double)added[index];
            }

            if (fare.Price != null)
            {
                fare.Price.SupplierPrice += difference;
                fare.Price.SupBaseFare += difference;
            }

            reason = string.Empty;
            return true;
        }
    }
}
