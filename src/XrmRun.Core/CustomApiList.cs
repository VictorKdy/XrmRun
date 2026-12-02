using System;
using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>The Custom APIs of a connection as read from its customapi table at one moment (spec 7.2, 10.5), by unique name.</summary>
    public sealed class CustomApiList
    {
        readonly HashSet<string> _names;

        public CustomApiList(IEnumerable<CustomApi> apis)
        {
            All = (apis ?? Enumerable.Empty<CustomApi>()).Where(a => a != null && a.UniqueName.Length > 0)
                .OrderBy(a => a.UniqueName, StringComparer.OrdinalIgnoreCase).ToList();
            _names = new HashSet<string>(All.Select(a => a.UniqueName), StringComparer.OrdinalIgnoreCase);
        }

        public IReadOnlyList<CustomApi> All { get; }

        /// <summary>Whether a message name is one of these APIs, ignoring case.</summary>
        public bool Contains(string message) => !string.IsNullOrWhiteSpace(message) && _names.Contains(message.Trim());

        /// <summary>The count line of the APIs tab: <c>5 Custom APIs, 2 from Microsoft hidden</c> (the hidden part only when some are).</summary>
        public string CountText(bool showMicrosoft)
        {
            var hidden = showMicrosoft ? 0 : All.Count(a => a.IsMicrosoft);
            return All.Count + (All.Count == 1 ? " Custom API" : " Custom APIs") + (hidden == 0 ? "" : ", " + hidden + " from Microsoft hidden");
        }

        /// <summary>
        /// The APIs the APIs tab lists: those whose unique or display name holds <paramref name="text"/> (ignoring case; all for an
        /// empty text), Microsoft ones only when <paramref name="showMicrosoft"/> is on.
        /// </summary>
        public IReadOnlyList<CustomApi> Search(string text, bool showMicrosoft)
        {
            var wanted = (text ?? string.Empty).Trim();
            bool Holds(string field) => wanted.Length == 0 || field.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0;
            return All.Where(a => (showMicrosoft || !a.IsMicrosoft) && (Holds(a.UniqueName) || Holds(a.DisplayName))).ToList();
        }
    }
}
