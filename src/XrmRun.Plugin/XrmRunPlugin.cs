using System;
using System.ComponentModel.Composition;
using System.IO;
using System.Reflection;
using XrmToolBox.Extensibility;
using XrmToolBox.Extensibility.Interfaces;

namespace XrmRun.Plugin
{
    [Export(typeof(IXrmToolBoxPlugin)),
     ExportMetadata("Name", "XrmRun"),
     ExportMetadata("Description", "Compile and run C# scripts against a Dataverse environment."),
     ExportMetadata("SmallImageBase64", ToolIcon.SmallPngBase64),
     ExportMetadata("BigImageBase64", ToolIcon.BigPngBase64),
     ExportMetadata("BackgroundColor", ToolIcon.Blue),
     ExportMetadata("PrimaryFontColor", "White"),
     ExportMetadata("SecondaryFontColor", "LightGray")]
    public class XrmRunPlugin : PluginBase, INoConnectionRequired
    {
        // Set the environment variable XRMRUN_NO_RESOLVER=1 before starting XrmToolBox to test XrmToolBox's own
        // subfolder resolution alone.
        public static readonly bool OwnResolverOn = Environment.GetEnvironmentVariable("XRMRUN_NO_RESOLVER") != "1";

        // Registers the Plugins\XrmRun\ resolver before any Roslyn, AvalonEdit or XrmRun.Host type is touched (ADR-0001).
        static XrmRunPlugin()
        {
            SelfTest.Start();
            if (!OwnResolverOn) return;
            var dir = Path.Combine(Path.GetDirectoryName(typeof(XrmRunPlugin).Assembly.Location), "XrmRun");
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var file = Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
        }

        public override IXrmToolBoxPluginControl GetControl() => new XrmRunControl();
    }
}
