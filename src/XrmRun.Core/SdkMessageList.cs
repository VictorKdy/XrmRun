using System;
using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>One message of the Settings window's SDK messages list.</summary>
    public sealed class SdkMessageRow
    {
        internal SdkMessageRow(string message, Category? defaultCategory, Category? overridden, bool foundInEnvironment)
        {
            Message = message;
            Default = defaultCategory;
            Override = overridden;
            FoundInEnvironment = foundInEnvironment;
        }

        public string Message { get; }

        /// <summary>The category the tool gives the message; null for a name it does not list (Unknown, denied by default).</summary>
        public Category? Default { get; }

        /// <summary>The user's category for it; null when it has no override.</summary>
        public Category? Override { get; }

        /// <summary>True when the environment's sdkmessage table has this message and the tool does not list it.</summary>
        public bool FoundInEnvironment { get; }

        /// <summary>The category runs give it.</summary>
        public Category Effective => Override ?? Default ?? Category.Unknown;

        /// <summary>What the message does outside Dataverse; null when it stays inside or the tool does not list it.</summary>
        public ExternalSendKind ExternalSend => MessageClassifier.ExternalSendOf(Message);

        /// <summary>The default as the list shows it: <c>Data write</c>, <c>Unknown (found in this environment)</c>.</summary>
        public string DefaultText =>
            Default is Category category ? PolicyLabels.Of(category)
                : FoundInEnvironment ? "Unknown (found in this environment)" : "Unknown (not in the tool's list)";
    }

    /// <summary>
    /// The Settings window's SDK messages list (spec 7.2): every message the default classification lists, the names the user gave an
    /// override, and the messages an environment's sdkmessage table has that the tool does not list, by name ignoring case.
    /// </summary>
    public sealed class SdkMessageList
    {
        /// <param name="overrides">The user's message overrides.</param>
        /// <param name="environmentMessages">The names in the environment's sdkmessage table; null when it was not read.</param>
        /// <param name="isCustomApi">Whether a name is one of the environment's Custom APIs, which the APIs tab handles; null: none is.</param>
        public SdkMessageList(IEnumerable<MessageOverride> overrides, IEnumerable<string> environmentMessages = null, Func<string, bool> isCustomApi = null)
        {
            var lookup = new MessageOverrides(overrides);
            var names = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // name -> found in the environment
            foreach (var name in MessageClassifier.DefaultMessages) names[name] = false;
            foreach (var entry in overrides ?? new MessageOverride[0])
            {
                var name = entry?.Message?.Trim();
                if (lookup.Of(name) != null && !names.ContainsKey(name)) names[name] = false;
            }
            foreach (var found in environmentMessages ?? new string[0])
            {
                var name = found?.Trim();
                if (!MessageClassifier.CanOverride(name) || MessageClassifier.IsListed(name) || (isCustomApi != null && isCustomApi(name))) continue;
                names[name] = true; // a name already there keeps its first spelling
            }
            All = names.Select(n => new SdkMessageRow(n.Key, MessageClassifier.IsListed(n.Key) ? MessageClassifier.Classify(n.Key) : (Category?)null, lookup.Of(n.Key), n.Value))
                .OrderBy(r => r.Message, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public IReadOnlyList<SdkMessageRow> All { get; }

        /// <summary>The messages whose name holds <paramref name="text"/>, ignoring case; all of them for an empty text.</summary>
        public IReadOnlyList<SdkMessageRow> Search(string text)
        {
            var wanted = (text ?? string.Empty).Trim();
            return All.Where(r => wanted.Length == 0 || r.Message.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        /// <summary>The count line: <c>395 messages, 2 changed, 1 found in this environment</c> (each part only when not zero).</summary>
        public string CountText
        {
            get
            {
                var changed = All.Count(r => r.Override != null);
                var found = All.Count(r => r.FoundInEnvironment);
                return All.Count + " messages" + (changed == 0 ? "" : ", " + changed + " changed") + (found == 0 ? "" : ", " + found + " found in this environment");
            }
        }
    }
}
