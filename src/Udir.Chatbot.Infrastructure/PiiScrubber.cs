using System.Text.RegularExpressions;
using Udir.Chatbot.Core;

namespace Udir.Chatbot.Infrastructure;

public sealed class PiiScrubber : IPiiScrubber
{
    private static readonly Regex Email = new(@"\b[\w.%+-]+@[\w.-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex NationalId = new(@"(?<!\d)\d{11}(?!\d)", RegexOptions.Compiled);
    private static readonly Regex Phone = new(@"(?<!\w)(?:\+47[\s.-]?)?(?:\d[\s.-]?){8}(?!\w)", RegexOptions.Compiled);

    public string Scrub(string text)
    {
        var scrubbed = Email.Replace(text, "[EMAIL]");
        scrubbed = NationalId.Replace(scrubbed, "[FODSELSNUMMER]");

        return Phone.Replace(scrubbed, "[PHONE]");
    }
}
