using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using McTools.Xrm.Connection;
using Microsoft.Xrm.Sdk;
using XrmRun.Core;
using XrmRun.Host;
using XrmRun.Host.Fake;

namespace XrmRun.Plugin
{
    /// <summary>
    /// The connection a script tab runs against (spec 10.2, 11): XrmToolBox's main connection or one of the tool's additional
    /// connections, with its Layer A (keyed by the id of the ConnectionDetail XrmToolBox handed over), its Custom API and user caches,
    /// and its bridge. Several tabs may share one; a change made in one tab's Policy or APIs tab shows in the others. Touched on the
    /// UI thread only.
    /// </summary>
    sealed class TabConnection
    {
        // Self-test fake service (CODING_STANDARDS): confirmed connections with made-up names, never a real connection's. The main one
        // is Contoso Dev (alias dev); Add a connection offers Contoso UAT (alias uat).
        internal const string FakeAlias = "dev", FakeName = "Contoso Dev", FakeWebUrl = "https://contoso-dev.crm.example/";
        internal const string FakeUatAlias = "uat", FakeUatName = "Contoso UAT", FakeUatWebUrl = "https://contoso-uat.crm.example/";

        // The fake's records; FakeService records the requests sent to it. UI reads (the Custom API list) go to the records straight.
        readonly InMemoryOrganizationService _fakeStore;
        readonly string _fakeAlias, _fakeName, _fakeUrl;
        readonly EnvironmentTag _fakeTag;
        LayerASettings _layerA;
        // The fake service's policy: a confirmed one of its tag, changed in the Policy tab for this session only.
        LayerAPolicy _fakePolicy;
        CustomApiCache _customApis;

        TabConnection(InMemoryOrganizationService fakeStore, string alias, string name, string url, EnvironmentTag tag)
        {
            _fakeStore = fakeStore;
            if (fakeStore == null) return;
            _fakeAlias = alias;
            _fakeName = name;
            _fakeUrl = url;
            _fakeTag = tag;
            FakeService = new RecordingOrganizationService(fakeStore);
            _fakePolicy = FakeDefaultPolicy();
        }

        /// <summary>The self-test's main fake connection (Contoso Dev, alias dev) with its sample records.</summary>
        public static TabConnection Fake() => new TabConnection(SampleStore(), FakeAlias, FakeName, FakeWebUrl, EnvironmentTag.Dev);

        /// <summary>The self-test's additional fake connection (Contoso UAT, alias uat), with sample records of its own.</summary>
        public static TabConnection FakeUat() => new TabConnection(SampleStore(), FakeUatAlias, FakeUatName, FakeUatWebUrl, EnvironmentTag.UAT);

        static InMemoryOrganizationService SampleStore() => new InMemoryOrganizationService().AddSampleUsers().AddSampleCustomApis().AddSampleSdkMessages();

        /// <summary>XrmToolBox's main connection, none yet until <see cref="Retarget"/>.</summary>
        public static TabConnection Main() => new TabConnection(null, null, null, null, EnvironmentTag.Other);

        /// <summary>
        /// One of the tool's additional connections (spec 10.2), with the service XrmToolBox handed over with it (null when none came:
        /// the APIs tab and the user picker then have nothing to read). Nothing connects here, on the UI thread.
        /// </summary>
        public static TabConnection Additional(ConnectionDetail detail, IOrganizationService service)
        {
            var connection = new TabConnection(null, null, null, null, EnvironmentTag.Other) { IsAdditional = true };
            connection.Retarget(service, detail);
            return connection;
        }

        public RecordingOrganizationService FakeService { get; }
        public bool IsFake => FakeService != null;
        /// <summary>True for a connection added to the tool (Add a connection), false for XrmToolBox's main one.</summary>
        public bool IsAdditional { get; private set; }
        /// <summary>The fake's records, for UI reads; null for a real connection.</summary>
        public IOrganizationService FakeStore => _fakeStore;

        /// <summary>The id of the ConnectionDetail XrmToolBox handed over; null before the first connection.</summary>
        public Guid? Id { get; private set; }
        public ConnectionDetail Detail { get; private set; }
        /// <summary>The service XrmToolBox handed over; XrmRun never sets anything on it (spec 6.4).</summary>
        public IOrganizationService Service { get; private set; }

        /// <summary>What tells two connections apart for the script tabs (<see cref="ScriptTabs"/>).</summary>
        public string Key => IsFake ? "fake:" + _fakeAlias : Id?.ToString() ?? "none";

        /// <summary>The connection as the side pane and the bar name it; null when there is none.</summary>
        public string Name => IsFake ? _fakeName : Id == null ? null : Detail?.ConnectionName ?? "This connection";

        /// <summary>Its web address; null when it has none.</summary>
        public string Url => IsFake ? _fakeUrl : Id == null ? null : Detail?.WebApplicationUrl;

        /// <summary>Its alias, as saved in Layer A (the fake's own for a fake); empty when none.</summary>
        public string Alias => IsFake ? _fakeAlias : _layerA?.Alias ?? string.Empty;

        /// <summary>
        /// The environment for the publish lock (spec 6.4): the organization unique name, else the web address; never the alias, so
        /// every tab on one environment shares the lock. The self-test's publishlock break mode gives each run an environment of its own.
        /// </summary>
        public string PublishEnvironment
        {
            get
            {
                if (SelfTest.BreakPublishLock) return Guid.NewGuid().ToString("N");
                if (IsFake) return _fakeUrl;
                return string.IsNullOrEmpty(Detail?.Organization) ? Detail?.WebApplicationUrl : Detail.Organization;
            }
        }

        /// <summary>
        /// XrmToolBox handed over a connection: its Layer A is the one saved under its id (alias empty and the tag guessed if none yet),
        /// and its caches start empty (another environment has other Custom APIs and users). The fake keeps its own.
        /// </summary>
        public void Retarget(IOrganizationService service, ConnectionDetail detail)
        {
            if (IsFake) return;
            Service = service;
            Detail = detail;
            _customApis = null;
            Users = null;
            UsersLoading = null;
            if (detail?.ConnectionId is Guid id) LoadLayerA(id);
        }

        /// <summary>Shows the Layer A saved for this id (self-test); the fake keeps its own.</summary>
        public void LoadLayerA(Guid id)
        {
            if (IsFake) return;
            Id = id;
            _layerA = LayerAStore.Load(id);
        }

        /// <summary>
        /// The Layer A policy: the saved one, else the defaults of the tag guessed from the URL and XrmToolBox highlighting (spec 7.4),
        /// which runs enforce as Other until the tag is confirmed. A fake is a confirmed connection of its tag.
        /// </summary>
        public LayerAPolicy Policy()
        {
            if (IsFake) return _fakePolicy;
            var highlight = Detail != null && Detail.IsEnvironmentHighlightSet ? Detail.EnvironmentHighlightingInfo?.Text : null;
            return (_layerA ?? new LayerASettings()).PolicyOrGuess(Detail?.WebApplicationUrl, highlight);
        }

        /// <summary>Sets a fake's policy (self-test); null puts back its confirmed default one.</summary>
        public void SetFakePolicy(LayerAPolicy policy) => _fakePolicy = policy ?? FakeDefaultPolicy();

        /// <summary>Spec 11: each Policy tab edit is saved at once, under the connection id; a fake's stays in memory.</summary>
        public void SavePolicy(LayerAPolicy policy)
        {
            if (IsFake) _fakePolicy = policy;
            else if (Id != null)
            {
                _layerA.Policy = policy;
                LayerAStore.Save(Id.Value, _layerA);
            }
        }

        /// <summary>Saves the alias as it is typed; false when there is nothing to save it under (a fake, no connection).</summary>
        public bool SaveAlias(string alias)
        {
            if (Id == null || IsFake) return false;
            _layerA.Alias = alias.Trim();
            LayerAStore.Save(Id.Value, _layerA);
            return true;
        }

        LayerAPolicy FakeDefaultPolicy()
        {
            var policy = LayerAPolicy.Defaults(_fakeTag);
            policy.TagConfirmed = true;
            return policy;
        }

        /// <summary>The Custom API cache (spec 7.2, 11): the fake's records, else the connection; null without a service.</summary>
        public CustomApiCache CustomApis
        {
            get
            {
                var source = _fakeStore ?? Service;
                if (_customApis == null && source != null) _customApis = new CustomApiCache(source);
                return _customApis;
            }
        }

        /// <summary>Where the user picker reads the users (spec 10.6); null without a service.</summary>
        public IOrganizationService UserSource => (IOrganizationService)FakeService ?? Service;

        /// <summary>The connection's users, loaded on first need; null until then.</summary>
        public UserDirectory Users { get; set; }
        public Task UsersLoading { get; set; }

        /// <summary>How the connection dropdown names it: its name and alias.</summary>
        public override string ToString()
        {
            var name = Name ?? "No connection";
            return string.IsNullOrWhiteSpace(Alias) ? name : name + " (" + Alias.Trim() + ")";
        }

        // Spec 8.1: the bridge of this connection, and what it serves (alias, connection, URL, tag); a change starts a new one.
        public BridgeServer Bridge { get; set; }
        public string BridgeServes { get; set; }
        /// <summary>Why the bridge doesn't serve although its switch is on; null otherwise.</summary>
        public string BridgeProblem { get; set; }
        public int BridgeSync { get; set; }
        public Task BridgeStopping { get; set; } = Task.CompletedTask;

        /// <summary>
        /// Spec 10.1: the agent runs on this connection that stopped midway (file and tab, oldest first), shown on the toolbar until
        /// the user clicks the warning or another agent run on the connection starts.
        /// </summary>
        public List<(string File, ScriptTab Tab)> StoppedAgentRuns { get; } = new List<(string File, ScriptTab Tab)>();
    }
}
