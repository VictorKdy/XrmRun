using System;
using System.Reflection;
using System.Windows.Forms;
using XrmToolBox.Extensibility;
using XrmToolBox.Extensibility.Interfaces;

namespace XrmRun.Spike
{
    public class SpikeControl : PluginControlBase, IMessageBusHost, IShortcutReceiver
    {
        public event EventHandler<MessageBusEventArgs> OnOutgoingMessage;
        public void OnIncomingMessage(MessageBusEventArgs message) { }
        // Asks XrmToolBox to open another tool (self-test only).
        public void Send(string tool) => OnOutgoingMessage?.Invoke(this, new MessageBusEventArgs(tool, true));

        // XrmToolBox forwards keys it did not reserve to the active tool through these. They only record what arrives
        // (shown in the status line) so the user can tell whether keys reach the tool when AvalonEdit has focus.
        int _shortcutCalls; string _lastShortcut = "none yet";
        public int ShortcutCalls => _shortcutCalls;
        public string LastShortcut => _lastShortcut;
        void Note(string kind, string key) { _shortcutCalls++; _lastShortcut = kind + " " + key; UpdateStatus(); }
        public void ReceiveKeyDownShortcut(KeyEventArgs e) => Note("KeyDown", e.KeyData.ToString());
        public void ReceiveKeyPressShortcut(KeyPressEventArgs e) => Note("KeyPress", e.KeyChar.ToString());
        public void ReceiveKeyUpShortcut(KeyEventArgs e) => Note("KeyUp", e.KeyData.ToString());
        public void ReceivePreviewKeyDownShortcut(PreviewKeyDownEventArgs e) => Note("PreviewKeyDown", e.KeyData.ToString());
        public void ReceiveShortcut(KeyEventArgs e) => Note("Shortcut", e.KeyData.ToString());

        private readonly Label _label = new Label { Dock = DockStyle.Top, Height = 52, Font = new System.Drawing.Font("Consolas", 10) };
        private readonly FlowLayoutPanel _bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, FlowDirection = FlowDirection.LeftToRight };
        private readonly Button _run = new Button { Text = "Compile && run", AutoSize = true };
        private readonly Button _save = new Button { Text = "Save (Ctrl+S)", AutoSize = true };
        private readonly CheckBox _bridge = new CheckBox { Text = "Bridge on (pipe xrmrun-spike)", AutoSize = true, Margin = new Padding(12, 6, 3, 3) };
        private readonly Label _status = new Label { Dock = DockStyle.Top, Height = 20, Font = new System.Drawing.Font("Consolas", 9) };
        private readonly TextBox _log = new TextBox { Dock = DockStyle.Bottom, Height = 110, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new System.Drawing.Font("Consolas", 10) };
        public readonly EditorPane Pane = new EditorPane();
        public readonly Bridge Bridge = new Bridge();
        string _saved = "not saved yet";
        bool _syncing;

        public SpikeControl()
        {
            // Added in reverse order for docking: the last added at the top.
            Controls.Add(Pane);
            Controls.Add(_log);
            Controls.Add(_status);
            _bar.Controls.AddRange(new Control[] { _run, _save, _bridge });
            Controls.Add(_bar);
            Controls.Add(_label);
            _run.Click += OnRun;
            _save.Click += (s, e) => Pane.Save();
            Pane.Saved += p => { _saved = "saved " + DateTime.Now.ToString("HH:mm:ss") + " to " + p; UpdateStatus(); };
            _bridge.CheckedChanged += (s, e) => { if (!_syncing) SetBridge(_bridge.Checked); };
            Load += OnLoad;
            UpdateStatus();
        }

        public bool SetBridge(bool on)
        {
            if (on) Bridge.Start(); else Bridge.Stop();
            if (_bridge.Checked != Bridge.IsOn) { _syncing = true; _bridge.Checked = Bridge.IsOn; _syncing = false; }
            _log.Text = on ? (Bridge.IsOn ? "Bridge on: " + @"\\.\pipe\" + Bridge.PipeName + Environment.NewLine + "ACL: " + Bridge.AclSddl : "Bridge failed to start: " + Bridge.Error) : "Bridge off";
            return Bridge.IsOn;
        }

        void UpdateStatus() => _status.Text = _saved + " | shortcut calls from XrmToolBox: " + _shortcutCalls + " (last: " + _lastShortcut + ")";

        private void OnLoad(object sender, EventArgs e)
        {
            // Put the breakpoint on the next line.
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            _label.Text =
                "XrmRun Spike version: " + version + Environment.NewLine +
                "CLR version: " + Environment.Version + Environment.NewLine +
                "64-bit process: " + Environment.Is64BitProcess;
            SelfTest.Run(this);
        }

        private void OnRun(object sender, EventArgs e)
        {
            try
            {
                var lines = Compiler.CompileAndRun(Pane.Editor.Text);
                lines.Add("Own AssemblyResolve handler: " + (SpikePlugin.OwnResolverOn ? "on" : "off"));
                _log.Text = string.Join(Environment.NewLine, lines);
            }
            catch (Exception ex)
            {
                _log.Text = "EXCEPTION: " + ex;
            }
        }
    }
}
