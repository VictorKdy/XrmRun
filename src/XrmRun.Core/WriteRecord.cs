using System;
using System.Collections.Generic;

namespace XrmRun.Core
{
    /// <summary>One write of a run, real or simulated (spec 9 <c>writes.json</c>): any request that is not Read.</summary>
    public sealed class WriteRecord
    {
        /// <param name="runAs">The user the write ran as (spec 4.3, 5), its domainname or else its id; null for the connected user.</param>
        /// <param name="externalSend">What the write does outside Dataverse (spec 7.2), or null when it stays inside.</param>
        public WriteRecord(string message, Category category, string targetTable, Guid? targetId, bool simulated, IReadOnlyList<KeyValuePair<string, object>> parameters = null,
            string runAs = null, ExternalSendKind externalSend = null)
        {
            ExternalSend = externalSend;
            RunAs = runAs;
            Message = message;
            Category = category;
            TargetTable = targetTable;
            TargetId = targetId;
            Simulated = simulated;
            Parameters = parameters ?? new KeyValuePair<string, object>[0];
        }

        /// <summary>The optional parameters XrmRun gave the write (the bypass ones, spec 4.3): sent, or for a simulated write, that would have been.</summary>
        public IReadOnlyList<KeyValuePair<string, object>> Parameters { get; }

        /// <summary>The user the write ran as (RunAs, As or TryAs), its domainname or else its id; null for the connected user.</summary>
        public string RunAs { get; }

        public string Message { get; }
        public Category Category { get; }
        /// <summary>The logical name of the record the request targets; null when it has no target.</summary>
        public string TargetTable { get; }
        /// <summary>The id of that record (a Create's new id); null when it has none.</summary>
        public Guid? TargetId { get; }
        /// <summary>What the write does outside Dataverse (an email, an AI call), or null when it stays inside.</summary>
        public ExternalSendKind ExternalSend { get; }

        /// <summary>True when DryRun kept it from being sent.</summary>
        public bool Simulated { get; }
    }
}
