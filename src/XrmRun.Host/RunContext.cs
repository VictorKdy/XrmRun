using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.Xrm.Sdk;
using Newtonsoft.Json;

namespace XrmRun.Host
{
    /// <summary>The Ctx a script receives for one run.</summary>
    sealed class RunContext : Ctx
    {
        readonly ServiceWrapper _service;
        readonly Action<string> _writeLine;
        readonly RunState _run;
        readonly RunCancel _cancel;
        readonly OutputFiles _files;
        readonly string _webUrl;
        readonly Impersonation _impersonation;

        /// <param name="webUrl">The connection's web address, for record links; null when unknown.</param>
        public RunContext(ServiceWrapper service, Action<string> writeLine, RunState run, IDictionary<string, object> state, RunCancel cancel, OutputFiles files, string webUrl,
            Impersonation impersonation, CheckRecorder checks)
        {
            Checks = checks;
            _impersonation = impersonation;
            _webUrl = string.IsNullOrWhiteSpace(webUrl) ? null : webUrl.Trim().TrimEnd('/') + "/";
            _files = files;
            _cancel = cancel;
            _service = service;
            _writeLine = writeLine;
            _run = run;
            State = state;
        }

        public override IOrganizationService Service => _service;

        /// <summary>The run's service wrapper this context sends through.</summary>
        public ServiceWrapper Wrapper => _service;

        /// <summary>The checks of the step or cleanup this context is in (ctx.Expect).</summary>
        public CheckRecorder Checks { get; }

        /// <summary>
        /// Spec 6.7: the steps' script survived a Force stop. Closes this context's service for good (that script keeps this
        /// context, and its checks no longer count) and returns a context on a new service wrapper of the run, for the cleanup. Both
        /// still share ctx.State, ctx.Run, the log and the output files.
        /// </summary>
        public RunContext HandOver()
        {
            var service = _service.HandOver();
            return new RunContext(service, _writeLine, _run, State, _cancel, _files, _webUrl, _impersonation.On(service), Checks.HandOver());
        }

        public override IDictionary<string, object> State { get; }

        public override RunInfo Run => _run;

        public override void Log(params object[] parts)
        {
            _writeLine(string.Concat((parts ?? new object[0]).Select(p => p is EntityReference record ? Describe(record) : p?.ToString())));
        }

        // account "Contoso" <id> <link>: the name when set, the link when the web address is known.
        string Describe(EntityReference record) =>
            record.LogicalName + (record.Name == null ? "" : " \"" + record.Name + "\"") + " " + record.Id.ToString("D") + (_webUrl == null ? "" : " <" + FormUrl(record) + ">");

        public override string Link(EntityReference record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record), "Link: record is null.");
            if (_webUrl == null) throw new InvalidOperationException("Link: this connection's web address is unknown, so XrmRun can't build a record link.");
            return FormUrl(record);
        }

        string FormUrl(EntityReference record) =>
            _webUrl + "main.aspx?etn=" + Uri.EscapeDataString(record.LogicalName ?? "") + "&id=" + record.Id.ToString("D") + "&pagetype=entityrecord";

        public override void Fail(string reason)
        {
            throw new ScriptFailedException(reason);
        }

        public override void Expect(bool condition, string message) => Checks.Record(condition, message);

        // Spec 6.7: the label is kept and logged before the cancel check, so the run tells how far it got even when it stops here.
        public override void Checkpoint(string label)
        {
            _run.Reach(label);
            _writeLine("Checkpoint · " + label);
            _cancel.ThrowIfRequested();
        }

        public override void CheckCancel() => _cancel.ThrowIfRequested();

        public override void As(string user, Action<IOrganizationService> body) => _impersonation.As(user, body);

        public override TryResult TryAs(string user, Action<IOrganizationService> body) => _impersonation.TryAs(user, body);

        public override IReadOnlyList<string> RolesOf(string user) => _impersonation.RolesOf(user);

        public override void DeleteTracked() => _service.DeleteTracked();

        public override void RollbackUpdates() => _service.RollbackUpdates();

        public override void SaveFile(string path, byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes), "SaveFile: bytes is null.");
            var written = _files.Write(nameof(SaveFile), path, stream => stream.Write(bytes, 0, bytes.Length));
            _writeLine("SaveFile · " + written + " (" + bytes.Length + (bytes.Length == 1 ? " byte)" : " bytes)"));
        }

        public override void Json(string path, object value)
        {
            // Serialized before the file is touched: a value that can't be written leaves no file.
            var bytes = Utf8.GetBytes(JsonConvert.SerializeObject(value, SdkJson.Settings));
            _writeLine("Json · " + _files.Write(nameof(Json), path, stream => stream.Write(bytes, 0, bytes.Length)));
        }

        static readonly Encoding Utf8 = new UTF8Encoding(false);

        // Dataverse's largest block for DownloadBlock.
        const int DownloadBlockSize = 4 * 1024 * 1024;

        public override void DownloadFileColumn(EntityReference record, string column, string path)
        {
            if (record == null) throw new ArgumentNullException(nameof(record), "DownloadFileColumn: record is null.");
            if (string.IsNullOrWhiteSpace(column)) throw new ArgumentException("DownloadFileColumn: the column name is empty.", nameof(column));
            // The messages go through ctx.Service like the script's own: classified Read, so sent in DryRun too, and Cancel stops
            // the download before its next block.
            var started = _service.Execute(new OrganizationRequest("InitializeFileBlocksDownload") { ["Target"] = record, ["FileAttributeName"] = column });
            var token = (string)started.Results["FileContinuationToken"];
            var size = Convert.ToInt64(started.Results["FileSizeInBytes"]);
            var chunked = !started.Results.TryGetValue("IsChunkingSupported", out var supported) || supported as bool? != false;
            var blocks = 0;
            var written = _files.Write(nameof(DownloadFileColumn), path, stream =>
            {
                // Without chunking, Dataverse sends the whole file in one block.
                var blockSize = chunked ? DownloadBlockSize : Math.Max(size, 1);
                for (long offset = 0; offset < size; offset += blockSize)
                {
                    var block = _service.Execute(new OrganizationRequest("DownloadBlock") { ["FileContinuationToken"] = token, ["Offset"] = offset, ["BlockLength"] = blockSize });
                    var data = (byte[])block.Results["Data"];
                    stream.Write(data, 0, data.Length);
                    blocks++;
                }
            });
            _writeLine("DownloadFileColumn · " + record.LogicalName + " " + record.Id.ToString("D") + " " + column + " → " + written
                + " (" + size + (size == 1 ? " byte, " : " bytes, ") + blocks + (blocks == 1 ? " block)" : " blocks)"));
        }

        public override void Csv(string path, IEnumerable<Entity> rows) => Csv(path, (IEnumerable<object>)rows);

        public override void Csv(string path, IEnumerable<object> rows)
        {
            // The rows are read whole before the file is touched: a query that fails part-way leaves no file.
            var bytes = CsvWriter.Write(rows, _files.CsvSeparator, out var count);
            var written = _files.Write(nameof(Csv), path, stream => stream.Write(bytes, 0, bytes.Length), isCsv: true);
            _writeLine("Csv · " + written + " (" + count + (count == 1 ? " row)" : " rows)"));
        }

        // Spec 5, 6.7: each attempt is logged with its number and the time since the first one. The last wait is cut short so the
        // last attempt falls on the deadline.
        public override T PollUntil<T>(Func<T> probe, int timeoutSec, int intervalSec)
        {
            if (probe == null) throw new ArgumentNullException(nameof(probe));
            if (timeoutSec < 0) throw new ArgumentOutOfRangeException(nameof(timeoutSec), timeoutSec, "PollUntil: timeoutSec can't be negative.");
            if (intervalSec < 1) throw new ArgumentOutOfRangeException(nameof(intervalSec), intervalSec, "PollUntil: intervalSec must be 1 or more.");
            var clock = Stopwatch.StartNew();
            var deadline = TimeSpan.FromSeconds(timeoutSec);
            var interval = TimeSpan.FromSeconds(intervalSec);
            var lastTry = false;
            string Attempt(int number, string outcome) =>
                "PollUntil · attempt " + number + " · " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s · " + outcome;
            // A safe point on entry too, for a probe that sends no request.
            _cancel.ThrowIfRequested();
            for (var attempt = 1; ; attempt++)
            {
                T found;
                try { found = probe(); }
                catch (Exception thrown) when (!(thrown is RunCancelledException))
                {
                    _writeLine(Attempt(attempt, "the probe threw " + thrown.GetType().Name));
                    throw;
                }
                _writeLine(Attempt(attempt, found == null ? "nothing yet" : "found"));
                if (found != null) return found;
                var left = deadline - clock.Elapsed;
                if (lastTry || left <= TimeSpan.Zero)
                {
                    _writeLine("PollUntil · timed out after " + timeoutSec + " s (" + attempt + (attempt == 1 ? " attempt)" : " attempts)"));
                    return null;
                }
                lastTry = left <= interval;
                _cancel.Wait(lastTry ? left : interval);
            }
        }
    }
}
