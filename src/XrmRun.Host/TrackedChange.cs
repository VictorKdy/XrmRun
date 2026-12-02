using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;

namespace XrmRun.Host
{
    /// <summary>
    /// One entry of tracked.json (spec 6.6, 9): a record the run created, or the old values of the columns an Update changed.
    /// </summary>
    sealed class TrackedChange
    {
        TrackedChange(TrackedAction action, EntityReference record, IReadOnlyList<string> columns, Entity before)
        {
            Action = action;
            Record = record;
            Columns = columns;
            Before = before;
        }

        public TrackedAction Action { get; }
        public EntityReference Record { get; }
        /// <summary>An Update's columns; empty for a Create.</summary>
        public IReadOnlyList<string> Columns { get; }
        /// <summary>The record as Dataverse returned it before the Update, with only its columns; null for a Create.</summary>
        public Entity Before { get; }

        public static TrackedChange Create(EntityReference record) => new TrackedChange(TrackedAction.Create, record, new string[0], null);

        public static TrackedChange Update(EntityReference record, IReadOnlyList<string> columns, Entity before) => new TrackedChange(TrackedAction.Update, record, columns, before);

        /// <summary>
        /// The old value of each updated column. Dataverse leaves an empty column out of a Retrieve, so a column missing from
        /// <see cref="Before"/> was null.
        /// </summary>
        public IEnumerable<KeyValuePair<string, object>> OldValues =>
            Columns.Select(c => new KeyValuePair<string, object>(c, Before != null && Before.Contains(c) ? Before[c] : null));

        /// <summary>The Update that puts the old values back.</summary>
        public Entity Restore()
        {
            var entity = new Entity(Record.LogicalName, Record.Id);
            foreach (var value in OldValues) entity[value.Key] = value.Value;
            return entity;
        }
    }

    /// <summary>What a tracked change records; written as its name in tracked.json.</summary>
    enum TrackedAction
    {
        Create,
        Update
    }
}
