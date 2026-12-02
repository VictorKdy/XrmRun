using System;
using System.Collections.Generic;

namespace XrmRun.Core
{
    /// <summary>
    /// The user's message overrides as a run looks them up (spec 7.2), by message name ignoring case. Fixed once built, so a run
    /// keeps the overrides it started with.
    /// </summary>
    public sealed class MessageOverrides
    {
        public static readonly MessageOverrides None = new MessageOverrides(null);

        readonly Dictionary<string, Category> _byName = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);

        /// <param name="overrides">
        /// The saved entries; the last one for a name wins. An entry no run could use is left out: an empty name, a wrapper
        /// (classified by its inner requests), or CustomAPI, a category only the connection's customapi table gives.
        /// </param>
        public MessageOverrides(IEnumerable<MessageOverride> overrides)
        {
            foreach (var entry in overrides ?? new MessageOverride[0])
            {
                var name = entry?.Message?.Trim();
                if (!MessageClassifier.CanOverride(name) || entry.Category == Category.CustomAPI) continue;
                _byName[name] = entry.Category;
            }
        }

        public int Count => _byName.Count;

        /// <summary>The category the user gave this message; null when it has no override.</summary>
        public Category? Of(string message) =>
            message != null && _byName.TryGetValue(message.Trim(), out var category) ? category : (Category?)null;
    }
}
