using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace XrmRun.Plugin
{
    // The tool icon (scripts\dev\make-tool-icon.ps1 generates ToolIcon.g.cs): the list images go out as export metadata, the tab
    // icon is set on the control.
    internal static partial class ToolIcon
    {
        static Icon _tab;

        // The tab's icon at the small icon size of the screen's scaling (16 px at 100 %, 24 px at 150 %), built once: XrmToolBox
        // shows it on the tool's tab and window.
        public static Icon Tab()
        {
            if (_tab != null) return _tab;
            using (var stream = new MemoryStream(Convert.FromBase64String(TabIcoBase64)))
                return _tab = new Icon(stream, SystemInformation.SmallIconSize);
        }
    }
}
