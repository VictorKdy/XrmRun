using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// What an external send does outside Dataverse (spec 7.2): an email, a fax, an AI call. A message's kind sits next to its
    /// category in <see cref="MessageClassifier"/>; the run log, the status line and run.json name it with these words.
    /// </summary>
    public sealed class ExternalSendKind
    {
        public static readonly ExternalSendKind Email = new ExternalSendKind("email", "emails", "send", "sent");
        public static readonly ExternalSendKind Fax = new ExternalSendKind("fax", "faxes", "send", "sent");
        public static readonly ExternalSendKind AiCall = new ExternalSendKind("AI call", "AI calls", "make", "made");

        /// <summary>Starts every log line about external sends; the log pane highlights such lines.</summary>
        public const string Marker = "⚠ ";

        readonly string _plural;
        readonly string _verb;
        readonly string _pastVerb;

        ExternalSendKind(string name, string plural, string verb, string pastVerb)
        {
            Name = name;
            _plural = plural;
            _verb = verb;
            _pastVerb = pastVerb;
        }

        /// <summary>The kind as run.json writes it: "email", "fax", "AI call".</summary>
        public string Name { get; }

        /// <summary>"would send 3 emails" for simulated sends, "made 1 AI call" for real ones.</summary>
        public string Describe(int count, bool simulated) => (simulated ? "would " + _verb : _pastVerb) + " " + count + " " + (count == 1 ? Name : _plural);

        /// <summary>
        /// The external sends among <paramref name="writes"/>, one phrase per kind and per real or simulated, in the order each first
        /// happened: "would send 3 emails", "sent 1 fax".
        /// </summary>
        public static IReadOnlyList<string> Describe(IEnumerable<WriteRecord> writes) =>
            writes.Where(w => w.ExternalSend != null)
                .GroupBy(w => new { w.ExternalSend, w.Simulated })
                .Select(g => g.Key.ExternalSend.Describe(g.Count(), g.Key.Simulated))
                .ToList();

        public override string ToString() => Name;
    }
}
