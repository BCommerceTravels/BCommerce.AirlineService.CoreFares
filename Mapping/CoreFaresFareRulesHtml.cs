using System.Net;
using System.Text;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// Draws a sector's fare rules in the Amadeus design (owner 2026-12-17): the same markup and inline styles as
    /// <c>AmadeusProvider.BuildFareRuleHtml</c> (which mirrors TripServices), so CoreFares rules look like every other supplier's.
    /// One accordion per sector: a blue title bar, then one collapsible panel per category, the first one open. Native
    /// <c>&lt;details&gt;</c>/<c>&lt;summary&gt;</c>, so it needs no script or stylesheet. Every supplier value is HTML-encoded.
    /// </summary>
    internal static class CoreFaresFareRulesHtml
    {
        private const string AccordionOpen =
            "<div class='fare-rule-accordion' style='margin-bottom:16px;font-family:Arial,Helvetica,sans-serif;border:1px solid #d0d7e2;border-radius:6px;overflow:hidden;'>";
        private const string TitleOpen = "<div class='fare-rule-title' style='background:#18407B;color:#fff;padding:10px 14px;font-size:14px;'>";
        private const string TitleSeparator = " &nbsp;|&nbsp; ";
        private const string OpenPanel = "<details class='fare-rule-panel' open style='border-top:1px solid #e2e6ee;'>";
        private const string ClosedPanel = "<details class='fare-rule-panel' style='border-top:1px solid #e2e6ee;'>";
        private const string SummaryOpen =
            "<summary style='cursor:pointer;list-style:none;padding:9px 14px;background:#eef2f8;font-weight:bold;font-size:13px;color:#18407B;'>";
        private const string TextOpen = "<pre style='white-space:pre-wrap;font-size:12px;margin:0;padding:10px 14px;background:#fff;'>";
        private const string HtmlOpen = "<div style='font-size:12px;margin:0;padding:10px 14px;background:#fff;overflow-x:auto;'>";
        private const string TableOpen =
            "<div style='padding:10px 14px;background:#fff;overflow-x:auto;'><table style='width:100%;border-collapse:collapse;font-size:12px;'>";
        private const string HeaderCellOpen = "<th style='text-align:left;padding:6px 8px;border:1px solid #e2e6ee;background:#f6f8fb;color:#18407B;'>";
        private const string CellOpen = "<td style='padding:6px 8px;border:1px solid #e2e6ee;'>";

        /// <summary>One panel's title and its body, already HTML.</summary>
        internal sealed record Panel(string Title, string BodyHtml);

        /// <summary>The sector's accordion: "<b>airline</b> | route | fare type" (the parts given) and its panels, the first one open.</summary>
        public static string Accordion(string airline, string route, string fareType, IReadOnlyList<Panel> panels)
        {
            var html = new StringBuilder(AccordionOpen).Append(TitleOpen);
            html.Append("<strong>").Append(Encode(airline)).Append("</strong>");
            foreach (var part in new[] { route, fareType }.Where(part => part.Length > 0))
            {
                html.Append(TitleSeparator).Append("<span>").Append(Encode(part)).Append("</span>");
            }

            html.Append("</div>");
            for (int index = 0; index < panels.Count; index++)
            {
                html.Append(index == 0 ? OpenPanel : ClosedPanel)
                    .Append(SummaryOpen).Append(Encode(panels[index].Title)).Append("</summary>")
                    .Append(panels[index].BodyHtml)
                    .Append("</details>");
            }

            return html.Append("</div>").ToString();
        }

        /// <summary>A panel of supplier rule text, encoded, its line breaks kept.</summary>
        public static Panel TextPanel(string title, string text) => new(title, TextOpen + Encode(text) + "</pre>");

        /// <summary>A panel of supplier rule text written in HTML, shown as formatting through <see cref="CoreFaresRuleHtml.Clean"/>.</summary>
        public static Panel HtmlPanel(string title, string supplierHtml) => new(title, HtmlOpen + CoreFaresRuleHtml.Clean(supplierHtml) + "</div>");

        /// <summary>A panel holding one table; every header and cell value is encoded.</summary>
        public static Panel TablePanel(string title, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
        {
            var html = new StringBuilder(TableOpen).Append("<thead><tr>");
            foreach (var header in headers)
            {
                html.Append(HeaderCellOpen).Append(Encode(header)).Append("</th>");
            }

            html.Append("</tr></thead><tbody>");
            foreach (var row in rows)
            {
                html.Append("<tr>");
                foreach (var cell in row)
                {
                    html.Append(CellOpen).Append(Encode(cell)).Append("</td>");
                }

                html.Append("</tr>");
            }

            return new Panel(title, html.Append("</tbody></table></div>").ToString());
        }

        private static string Encode(string text) => WebUtility.HtmlEncode(text);
    }
}
