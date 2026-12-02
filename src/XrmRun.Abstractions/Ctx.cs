using Microsoft.Xrm.Sdk;

namespace XrmRun
{
    /// <summary>What a script gets for one run (spec section 5).</summary>
    public abstract class Ctx
    {
        /// <summary>The service this run talks to Dataverse through.</summary>
        public abstract IOrganizationService Service { get; }

        /// <summary>
        /// Writes one line to the run log: the parts joined in order. An EntityReference part is written as its table, its name
        /// in quotes when set, its id and its record link in angle brackets when the connection's web address is known:
        /// <c>account "Contoso" 3f2a… &lt;https://…/main.aspx?etn=account&amp;id=3f2a…&amp;pagetype=entityrecord&gt;</c>. In the log
        /// pane, URLs and repo paths are links.
        /// </summary>
        public abstract void Log(params object[] parts);

        /// <summary>The URL of the record's form in the connection's environment. Fails the step when that web address is unknown.</summary>
        public abstract string Link(EntityReference record);

        /// <summary>Ends the run with status Failed and this reason. Does not return.</summary>
        public abstract void Fail(string reason);

        /// <summary>
        /// Records a check and goes on: the log shows <c>✓ message</c> when <paramref name="condition"/> is true, <c>✗ message</c>
        /// otherwise, and run.json lists it in <c>checks</c>. When the step ends, if any of its checks failed, the step ends Failed
        /// ("1 of 3 checks failed: " and the first failed message) and the later steps don't run; the cleanup runs as usual. An
        /// exception or <see cref="Fail"/> after a failed check gives the reason instead; the checks stay listed. In the [Cleanup]
        /// method, a failed check fails the cleanup. Use it for what a test asserts, and <see cref="Fail"/> to stop at once.
        /// </summary>
        public abstract void Expect(bool condition, string message);

        /// <summary>
        /// Logs this label as the run's progress and keeps it as <c>ctx.Run.LastCheckpoint</c> (run.json <c>lastCheckpoint</c>), then
        /// stops the run here if the user clicked Cancel.
        /// </summary>
        public abstract void Checkpoint(string label);

        /// <summary>Stops the run here if the user clicked Cancel; logs nothing. Call it in long loops that send no request.</summary>
        public abstract void CheckCancel();

        /// <summary>
        /// Calls <paramref name="probe"/> until it returns something other than null, and returns that. Waits
        /// <paramref name="intervalSec"/> seconds (at least 1) between attempts and logs each one. Returns null, and logs it, once
        /// <paramref name="timeoutSec"/> seconds have passed without a result. Cancel stops the run here, even in the middle of a
        /// wait. An exception from the probe is not retried: it fails the step.
        /// </summary>
        public abstract T PollUntil<T>(System.Func<T> probe, int timeoutSec, int intervalSec) where T : class;

        /// <summary>
        /// Deletes every record this run created (listed in tracked.json), the last one first, except those the script already
        /// deleted through ctx.Service (their old values are dropped too, for RollbackUpdates). Each delete is a real write: it
        /// goes through the same rules as the script's own, and stops at Cancel. A delete that fails is logged and the others go
        /// on; the run then fails, naming the records left. In DryRun nothing was created, so nothing is deleted.
        /// </summary>
        public abstract void DeleteTracked();

        /// <summary>
        /// Puts back the values the columns had before each Update of this run, the last update first. The old values are kept
        /// only with the TrackChanges host const (on by default), read just before each Update. Each restore is a real write, under
        /// the same rules as the script's own, and stops at Cancel. A restore that fails is logged and the others go on; the run
        /// then fails, naming the records left.
        /// </summary>
        public abstract void RollbackUpdates();

        /// <summary>
        /// Writes <paramref name="bytes"/> as they are to <paramref name="path"/>, relative to the repo root (a base64 file from a
        /// Custom API response, for example), and lists the file in run.json <c>files</c>. Missing folders are created and an existing
        /// file is replaced. A path outside the repo root, or inside its <c>.xrmrun</c> or <c>.git</c> folder, fails the step.
        /// </summary>
        public abstract void SaveFile(string path, byte[] bytes);

        /// <summary>
        /// Writes <paramref name="value"/> as indented JSON (UTF-8, no BOM) to <paramref name="path"/>, under the same rules as
        /// <see cref="SaveFile"/>. Newtonsoft.Json serializes it; Dataverse values come out plain: an Entity as
        /// <c>{logicalName, id, attributes}</c>, an EntityReference as <c>{logicalName, id, name}</c>, a choice as
        /// <c>{option}</c>, choices as <c>{options}</c>, money as <c>{money}</c>, an aliased value as its value.
        /// </summary>
        public abstract void Json(string path, object value);

        /// <summary>
        /// Writes <paramref name="rows"/> as CSV to <paramref name="path"/>, under the same rules as <see cref="SaveFile"/>: UTF-8
        /// with a BOM (so Excel reads accents right), the separator the user picked in XrmRun's settings (by default the PC's list
        /// separator; run.json lists it with the file), CRLF line ends, a field in double quotes when it holds the separator, a
        /// quote, a line break or a leading or trailing space. The header lists every column of every row, in the order first
        /// seen. Values are raw, never the formatted labels: a lookup as its id, a choice as its number, choices as numbers joined
        /// by ';', money as its amount, numbers with a '.' decimal point, dates as ISO 8601 (UTC as Dataverse returns them),
        /// bools as true/false, an aliased value as its value, an empty column as an empty field.
        /// </summary>
        public abstract void Csv(string path, System.Collections.Generic.IEnumerable<Entity> rows);

        /// <summary>
        /// As <see cref="Csv(string, System.Collections.Generic.IEnumerable{Entity})"/>, for any objects: a row's columns are
        /// its public properties (an anonymous object works), or its keys for a dictionary, or its columns for an Entity.
        /// </summary>
        public abstract void Csv(string path, System.Collections.Generic.IEnumerable<object> rows);

        /// <summary>
        /// Downloads the file (or full-size image) held in <paramref name="column"/> of <paramref name="record"/> to
        /// <paramref name="path"/>, under the same rules as <see cref="SaveFile"/>, in blocks of 4 MB through ctx.Service
        /// (InitializeFileBlocksDownload, then DownloadBlock). These are reads: they run in DryRun too. Cancel stops it between
        /// blocks, and a download that stops part-way leaves no file.
        /// </summary>
        public abstract void DownloadFileColumn(EntityReference record, string column, string path);

        /// <summary>
        /// Runs <paramref name="body"/> with every request of this run (ctx.Service, and the service the body gets, which is the same)
        /// sent as <paramref name="user"/>: Dataverse's CallerId. The user is an email (domainname) or a systemuser id. Layer A must
        /// allow RunAs for this kind of run, and the user must be in its allowed users when it lists any; otherwise the run ends
        /// Blocked before the body runs. An unknown or disabled user fails the step. Once the body ends, even by an exception, the
        /// requests run as before (the RunAs user, else the connected user). As calls can be nested. Dataverse checks that the
        /// connected user may act on behalf of another user (prvActOnBehalfOfAnotherUser).
        /// </summary>
        public abstract void As(string user, System.Action<IOrganizationService> body);

        /// <summary>
        /// As <see cref="As"/>, but when Dataverse refuses a request of the body for want of access (a missing privilege, a record the
        /// user may not touch), the body stops there and the result is <see cref="TryResult.Denied"/>, with the privilege Dataverse
        /// named, instead of failing the step. Any other error still fails it.
        /// </summary>
        public abstract TryResult TryAs(string user, System.Action<IOrganizationService> body);

        /// <summary>
        /// The names of the security roles given to <paramref name="user"/> (an email or a systemuser id) directly, by name; not the
        /// roles of its teams. Reads only, as the connected user. An unknown user fails the step.
        /// </summary>
        public abstract System.Collections.Generic.IReadOnlyList<string> RolesOf(string user);

        /// <summary>The run this script is part of: its id, alias, mode, status so far, completed steps, last checkpoint and DryRun.</summary>
        public abstract RunInfo Run { get; }

        /// <summary>
        /// Values kept between steps and runs (spec 6.3), saved to <c>state@&lt;alias&gt;.json</c> after each step and loaded before the
        /// first one, so a later run of one step on the same alias reads what an earlier step stored (another alias starts empty). These come back as the same type: string, bool, int, long,
        /// double, decimal, Guid, DateTime, EntityReference (logical name, id, name). Lists come back as <c>List&lt;object&gt;</c>,
        /// dictionaries as <c>Dictionary&lt;string, object&gt;</c>, with their items kept the same way. Any other value must
        /// serialize with Newtonsoft.Json and comes back as its JSON: dictionaries, lists, strings, bools, whole numbers as long,
        /// other numbers as double. After each step the values are those a later run will read.
        /// </summary>
        public abstract System.Collections.Generic.IDictionary<string, object> State { get; }
    }
}
