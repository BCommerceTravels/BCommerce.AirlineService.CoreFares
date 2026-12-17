using System.Net;
using System.Text.RegularExpressions;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// CoreFares sends some rule texts as HTML (staging 2026-12: QR / AI penalty tables with <c>&lt;table border='1'&gt;</c>, <c>rowspan</c>,
    /// <c>&lt;ul&gt;&lt;li&gt;</c>, <c>&lt;fieldset&gt;&lt;legend&gt;</c>, <c>&amp;emsp;</c>). It is shown as formatting, never trusted as markup:
    /// the whole text is HTML-encoded first, then only allow-listed tags are written back, without any of the supplier's attributes
    /// (numeric <c>rowspan</c>/<c>colspan</c> on cells excepted) and with our own inline style. Any other tag (script, img, a, style …)
    /// stays visible as encoded text, so nothing the supplier sent is lost and nothing can run.
    /// </summary>
    internal static class CoreFaresRuleHtml
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

        private const string LineBreak = "<br/>";
        private const string CellStyle = " style='border:1px solid #d0d7e2;padding:4px 6px;text-align:left;vertical-align:top;'";
        private const string HeaderCellStyle = " style='border:1px solid #d0d7e2;padding:4px 6px;text-align:left;vertical-align:top;background:#f6f8fb;'";

        /// <summary>Allowed tags and the style each one gets; the supplier's own attributes are always dropped.</summary>
        private static readonly IReadOnlyDictionary<string, string> AllowedTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["b"] = string.Empty,
            ["strong"] = string.Empty,
            ["i"] = string.Empty,
            ["em"] = string.Empty,
            ["u"] = string.Empty,
            ["p"] = string.Empty,
            ["ul"] = string.Empty,
            ["ol"] = string.Empty,
            ["li"] = string.Empty,
            ["table"] = " style='border-collapse:collapse;margin:6px 0;font-size:12px;'",
            ["thead"] = string.Empty,
            ["tbody"] = string.Empty,
            ["tr"] = string.Empty,
            ["th"] = HeaderCellStyle,
            ["td"] = CellStyle,
            ["fieldset"] = " style='border:1px solid #e2e6ee;margin:6px 0;padding:6px 10px;'",
            ["legend"] = string.Empty
        };

        private static readonly Regex SupplierTag = new(
            @"<\s*/?\s*(?:b|strong|i|em|u|br|p|ul|ol|li|table|thead|tbody|tr|th|td|fieldset|legend)\b[^>]*>", Options, MatchTimeout);

        /// <summary>A tag after encoding: &amp;lt; [/] name [attributes] [/] &amp;gt; (encoded text holds no raw angle brackets).</summary>
        private static readonly Regex EncodedTag = new(@"&lt;\s*(/?)\s*([a-zA-Z]+)\b((?:(?!&gt;).)*?)&gt;", Options, MatchTimeout);

        /// <summary>A numeric rowspan/colspan, its quotes already encoded.</summary>
        private static readonly Regex CellSpan = new(@"\b(rowspan|colspan)\s*=\s*(?:&#39;|&quot;)?(\d{1,2})(?:&#39;|&quot;)?", Options, MatchTimeout);

        /// <summary>Named and numeric entities the supplier wrote (&amp;emsp; &amp;nbsp; …): written back, they are still only text.</summary>
        private static readonly Regex EncodedEntity = new(@"&amp;(nbsp|ensp|emsp|thinsp|amp|lt|gt|quot|apos|#\d{1,7}|#x[0-9a-f]{1,6});", Options, MatchTimeout);

        private static readonly Regex AnyTag = new(@"<[^>]*>", Options, MatchTimeout);
        private static readonly Regex AnyEntity = new(@"&[a-z0-9#]+;", Options, MatchTimeout);

        /// <summary>True when the text uses at least one HTML tag CoreFares writes rule texts with.</summary>
        public static bool IsHtml(string text) => SupplierTag.IsMatch(text);

        /// <summary>
        /// True when the text says something: what is left once tags, entities, '|' separators and white space are removed is
        /// not empty (staging sent a rule text of only "&lt;br/&gt; &lt;br/&gt; ||").
        /// </summary>
        public static bool HasContent(string text) =>
            AnyEntity.Replace(AnyTag.Replace(text, string.Empty), string.Empty).Any(c => !char.IsWhiteSpace(c) && c != '|');

        /// <summary>The supplier's HTML as safe HTML: encoded, then only the allow-listed tags written back with our styles.</summary>
        public static string Clean(string supplierHtml)
        {
            // Tags first, entities after: an entity written back first would turn the supplier's own "&lt;b&gt;" text into a tag.
            string withTags = EncodedTag.Replace(WebUtility.HtmlEncode(supplierHtml), Tag);
            return EncodedEntity.Replace(withTags, "&$1;");
        }

        private static string Tag(Match match)
        {
            string name = match.Groups[2].Value.ToLowerInvariant();
            if (name == "br")
            {
                return LineBreak; // <br>, <br/>, <br /> and the supplier's </br>
            }

            if (!AllowedTags.TryGetValue(name, out var style))
            {
                return match.Value; // not allowed: stays encoded, visible as text
            }

            if (match.Groups[1].Length > 0)
            {
                return "</" + name + ">";
            }

            string spans = name is "th" or "td"
                ? string.Concat(CellSpan.Matches(match.Groups[3].Value).Select(span => $" {span.Groups[1].Value.ToLowerInvariant()}='{span.Groups[2].Value}'"))
                : string.Empty;
            return "<" + name + spans + style + ">";
        }
    }
}
