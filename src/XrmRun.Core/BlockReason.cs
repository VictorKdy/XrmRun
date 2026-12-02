using System.Collections.Generic;

namespace XrmRun.Core
{
    /// <summary>What stopped a Blocked run, as <c>run.json</c> <c>blocked</c> holds it (spec 8.4).</summary>
    public sealed class BlockReason
    {
        /// <param name="category">The category of the refused request; null when no request was involved.</param>
        /// <param name="request">The refused request, like <c>Update account &lt;id&gt;</c>; null when none was involved.</param>
        /// <param name="details">The lines the log shows for the block (spec 7.3 for Layer A); null shows <c>Blocked: </c> and the rule.</param>
        public BlockReason(BlockLayer layer, string rule, Category? category = null, string request = null, IReadOnlyList<string> details = null)
        {
            Layer = layer;
            Rule = rule;
            Category = category;
            Request = request;
            Details = details;
        }

        /// <summary>The lines the log shows for the block, like the spec 7.3 message; null when the rule alone says it.</summary>
        public IReadOnlyList<string> Details { get; }

        public BlockLayer Layer { get; }
        /// <summary>The rule that blocked the run, in words the user can act on.</summary>
        public string Rule { get; }
        public Category? Category { get; }
        public string Request { get; }
    }
}
