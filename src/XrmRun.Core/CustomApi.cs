using System;

namespace XrmRun.Core
{
    /// <summary>One row of a connection's customapi table (spec 7.2, 10.5), as the APIs tab lists it.</summary>
    public sealed class CustomApi
    {
        /// <param name="uniqueName">customapi.uniquename: the message name a script sends.</param>
        /// <param name="boundEntity">The table the API is bound to (customapi.boundentitylogicalname); null or empty for a global API.</param>
        /// <param name="isManaged">customapi.ismanaged: true when a managed solution installed it.</param>
        public CustomApi(string uniqueName, string displayName, bool isFunction, string boundEntity, bool isManaged)
        {
            UniqueName = uniqueName?.Trim() ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            IsFunction = isFunction;
            BoundEntity = string.IsNullOrWhiteSpace(boundEntity) ? null : boundEntity.Trim();
            IsManaged = isManaged;
            if (MessageClassifier.IsListed(UniqueName)) SdkCategory = MessageClassifier.Classify(UniqueName);
        }

        public string UniqueName { get; }
        public string DisplayName { get; }
        /// <summary>True for a function (read with GET), false for an action.</summary>
        public bool IsFunction { get; }
        /// <summary>The table the API is bound to; null for a global API.</summary>
        public string BoundEntity { get; }
        public bool IsManaged { get; }

        /// <summary>What the API is, as its row in the APIs tab says it: <c>Function · unbound</c>, <c>Action · account</c>, plus the SDK category it keeps.</summary>
        public string Kind =>
            (IsFunction ? "Function" : "Action") + " · " + (BoundEntity ?? "unbound") + (SdkCategory is Category category ? " · SDK message, follows " + PolicyLabels.Of(category) : "");

        /// <summary>
        /// Whether the API comes from Microsoft, so the APIs tab hides it until asked. The customapi table has no publisher column and
        /// Microsoft documents no rule, so: managed, and named without a customization prefix (Microsoft's own messages) or with a
        /// prefix that starts with <c>ms</c> (msdyn_, mspp_, msft_...) or is <c>adx</c>. Only what the tab shows depends on it, never
        /// what a run may do.
        /// </summary>
        public bool IsMicrosoft
        {
            get
            {
                if (!IsManaged) return false;
                var underscore = UniqueName.IndexOf('_');
                if (underscore <= 0) return true;
                var prefix = UniqueName.Substring(0, underscore);
                return prefix.StartsWith("ms", StringComparison.OrdinalIgnoreCase) || string.Equals(prefix, "adx", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// The category the SDK table gives this name, which it keeps (spec 7.2), so its override does not apply; null for the
        /// usual case, a name only the customapi table knows, classified CustomAPI.
        /// </summary>
        public Category? SdkCategory { get; }
    }
}
