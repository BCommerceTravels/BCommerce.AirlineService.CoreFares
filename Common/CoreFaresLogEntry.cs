using System.Text;

namespace BCommerce.AirlineService.CoreFares.Common
{
    /// <summary>
    /// The text of one supplier archive file, in the layout the Amadeus package writes: the date and time, the method or
    /// status, the URL, every header (credential headers masked) and the body (password / token values masked). Only the
    /// archived COPY is built here: the request sent to CoreFares and the answer read from it are never changed.
    /// </summary>
    internal static class CoreFaresLogEntry
    {
        private const string NoBody = "(no body)";

        /// <summary>The outbound request, as sent.</summary>
        internal static string Request(HttpRequestMessage request, string? body)
        {
            var text = Stamped();
            text.AppendLine($"Method : {request.Method}");
            text.AppendLine($"URL : {request.RequestUri}");
            AppendHeaders(text, request.Headers, request.Content?.Headers);
            return AppendBody(text, body);
        }

        /// <summary>The answer, with the time it took.</summary>
        internal static string Response(HttpResponseMessage response, string? body, long elapsedMs)
        {
            var text = Stamped();
            text.AppendLine($"ElapsedMs : {elapsedMs}");
            text.AppendLine($"Status : {(int)response.StatusCode} {response.StatusCode}");
            text.AppendLine($"URL : {response.RequestMessage?.RequestUri}");
            AppendHeaders(text, response.Headers, response.Content?.Headers);
            return AppendBody(text, body);
        }

        /// <summary>No answer arrived (deadline passed, connection lost): what failed, after how long.</summary>
        internal static string NoResponse(HttpRequestMessage request, Exception failure, long elapsedMs)
        {
            var text = Stamped();
            text.AppendLine($"ElapsedMs : {elapsedMs}");
            text.AppendLine($"Status : no response ({failure.GetType().Name}: {failure.Message})");
            text.AppendLine($"URL : {request.RequestUri}");
            return AppendBody(text, null);
        }

        private static StringBuilder Stamped()
        {
            var text = new StringBuilder();
            text.AppendLine($"DateTimeUtc : {DateTime.UtcNow:o}");
            text.AppendLine($"DateTimeLocal : {DateTime.Now:o}");
            return text;
        }

        private static void AppendHeaders(StringBuilder text, params IEnumerable<KeyValuePair<string, IEnumerable<string>>>?[] headerSets)
        {
            text.AppendLine("Headers :");
            foreach (var header in headerSets.Where(set => set != null).SelectMany(set => set!))
            {
                text.AppendLine($"  {header.Key}: {SupplierLogRedactor.MaskHeaderValue(header.Key, header.Value)}");
            }
        }

        private static string AppendBody(StringBuilder text, string? body)
        {
            text.AppendLine("Body :");
            text.AppendLine(string.IsNullOrEmpty(body) ? NoBody : SupplierLogRedactor.RedactJson(body));
            return text.ToString();
        }
    }
}
