using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;

namespace XrmRun.Host
{
    /// <summary>
    /// What a run changed in Dataverse (spec 6.6): the records it created and, with TrackChanges, the old values of the records it
    /// updated. Each entry is appended to tracked.json as soon as Dataverse confirmed the write, so a cancel or crash leaves an
    /// accurate list. DeleteTracked and RollbackUpdates replay the list, the last entry first.
    /// </summary>
    sealed class ChangeTracker
    {
        readonly object _gate = new object();
        readonly bool _dryRun;
        readonly Action<TrackedChange> _append;
        readonly List<TrackedChange> _changes = new List<TrackedChange>();

        /// <param name="snapshotUpdates">The TrackChanges host const (spec 4.3).</param>
        /// <param name="dryRun">The DryRun host const: nothing is written, so nothing is tracked (said when a replay finds nothing).</param>
        /// <param name="append">Writes one entry to tracked.json; called under this tracker's lock.</param>
        public ChangeTracker(bool snapshotUpdates, bool dryRun, Action<TrackedChange> append)
        {
            SnapshotUpdates = snapshotUpdates;
            _dryRun = dryRun;
            _append = append;
        }

        /// <summary>True when each real Update's old values are read first and kept (TrackChanges).</summary>
        public bool SnapshotUpdates { get; }

        /// <summary>A Create Dataverse confirmed, with the id it returned.</summary>
        public void Created(EntityReference record) => Add(TrackedChange.Create(record));

        /// <summary>An Update Dataverse confirmed, with the values its columns had before.</summary>
        public void Updated(TrackedChange snapshot) => Add(snapshot);

        /// <summary>
        /// A Delete Dataverse confirmed (the script's own or DeleteTracked's): the record is gone, so neither replay touches it.
        /// tracked.json keeps its entries; writes.json lists the Delete.
        /// </summary>
        public void Deleted(EntityReference record)
        {
            lock (_gate) _changes.RemoveAll(c => c.Record.LogicalName == record.LogicalName && c.Record.Id == record.Id);
        }

        /// <summary>Deletes the records the run created, the last one first (ctx.DeleteTracked).</summary>
        /// <param name="execute">The run's service, so each delete follows the rules of any write.</param>
        public void DeleteTracked(Func<OrganizationRequest, OrganizationResponse> execute, Action<string> log) => Replay(Deletes, execute, log);

        /// <summary>Puts back the old values the run kept, the last update first (ctx.RollbackUpdates).</summary>
        /// <param name="execute">The run's service, so each update follows the rules of any write; it reads no old values itself.</param>
        public void RollbackUpdates(Func<OrganizationRequest, OrganizationResponse> execute, Action<string> log) => Replay(Restores, execute, log);

        static readonly Undo Deletes = new Undo(
            name: "DeleteTracked", undoes: TrackedAction.Create, doneVerb: "deleted", plural: "records",
            noneLeft: "this run created no record", needsTrackChanges: false,
            request: change => new DeleteRequest { Target = change.Record }, detail: change => "");

        static readonly Undo Restores = new Undo(
            name: "RollbackUpdates", undoes: TrackedAction.Update, doneVerb: "restored", plural: "updates",
            noneLeft: "this run kept no old values", needsTrackChanges: true,
            request: change => new UpdateRequest { Target = change.Restore() }, detail: change => " (" + string.Join(", ", change.Columns) + ")");

        // Undoes the entries of one kind, the last first. A failure is logged and the others go on; the run then fails naming what
        // is left. An entry undone leaves the list, so a second call does nothing twice. Cancel and a block stop it like any write.
        void Replay(Undo undo, Func<OrganizationRequest, OrganizationResponse> execute, Action<string> log)
        {
            List<TrackedChange> entries;
            lock (_gate) entries = _changes.FindAll(c => c.Action == undo.Undoes);
            if (entries.Count == 0)
            {
                var why = _dryRun ? " (DryRun writes nothing)" : undo.NeedsTrackChanges && !SnapshotUpdates ? " (TrackChanges is off)" : "";
                log(undo.Name + " · nothing to do: " + undo.NoneLeft + why);
                return;
            }
            var failures = new List<string>();
            for (var index = entries.Count - 1; index >= 0; index--)
            {
                var record = entries[index].Record.LogicalName + " " + entries[index].Record.Id;
                try { execute(undo.Request(entries[index])); }
                catch (Exception failed) when (IsFailure(failed))
                {
                    var reason = Faults.MessageOf(failed);
                    failures.Add(record + " (" + reason + ")");
                    log(undo.Name + " · " + record + " not " + undo.DoneVerb + ": " + reason);
                    continue;
                }
                lock (_gate) _changes.Remove(entries[index]);
                log(undo.Name + " · " + undo.DoneVerb + " " + record + undo.Detail(entries[index]));
            }
            log(undo.Name + " · " + (entries.Count - failures.Count) + " " + undo.DoneVerb + ", " + failures.Count + " failed");
            if (failures.Count > 0)
                throw new ScriptFailedException(undo.Name + ": " + failures.Count + " of " + entries.Count + " " + undo.Plural + " not " + undo.DoneVerb + ": " + string.Join("; ", failures) + ".");
        }

        // A failure of one entry, after which the others go on. Cancel, a block and a Force stop end the whole run.
        static bool IsFailure(Exception thrown) => !(thrown is RunCancelledException || thrown is RunBlockedException || thrown is ThreadAbortException);

        void Add(TrackedChange change)
        {
            // A Force stop never leaves tracked.json half written.
            Uninterruptible.Run(() =>
            {
                lock (_gate)
                {
                    _changes.Add(change);
                    _append(change);
                }
            });
        }

        // How DeleteTracked and RollbackUpdates undo their kind of entry, and how they say it.
        sealed class Undo
        {
            public Undo(string name, TrackedAction undoes, string doneVerb, string plural, string noneLeft, bool needsTrackChanges,
                Func<TrackedChange, OrganizationRequest> request, Func<TrackedChange, string> detail)
            {
                Name = name;
                Undoes = undoes;
                DoneVerb = doneVerb;
                Plural = plural;
                NoneLeft = noneLeft;
                NeedsTrackChanges = needsTrackChanges;
                Request = request;
                Detail = detail;
            }

            /// <summary>The Ctx method, first word of each log line.</summary>
            public string Name { get; }
            public TrackedAction Undoes { get; }
            /// <summary>"deleted", "restored": in "deleted account …", "not deleted", "2 deleted".</summary>
            public string DoneVerb { get; }
            /// <summary>What the failure message counts: "1 of 3 records not deleted".</summary>
            public string Plural { get; }
            /// <summary>Why there is nothing to do when the list is empty.</summary>
            public string NoneLeft { get; }
            /// <summary>True when its entries exist only with TrackChanges, so an empty list says it is off.</summary>
            public bool NeedsTrackChanges { get; }
            /// <summary>The write that undoes one entry.</summary>
            public Func<TrackedChange, OrganizationRequest> Request { get; }
            /// <summary>What the success line adds after the record (the restored columns).</summary>
            public Func<TrackedChange, string> Detail { get; }
        }
    }
}
