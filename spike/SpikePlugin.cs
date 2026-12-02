using System;
using System.ComponentModel.Composition;
using System.IO;
using System.Reflection;
using XrmToolBox.Extensibility;
using XrmToolBox.Extensibility.Interfaces;

namespace XrmRun.Spike
{
    [Export(typeof(IXrmToolBoxPlugin)),
     ExportMetadata("Name", "XrmRun Spike"),
     ExportMetadata("Description", "Throwaway spike: loads without a connection."),
     ExportMetadata("SmallImageBase64", null),
     ExportMetadata("BigImageBase64", null),
     ExportMetadata("BackgroundColor", "MediumBlue"),
     ExportMetadata("PrimaryFontColor", "White"),
     ExportMetadata("SecondaryFontColor", "LightGray")]
    public class SpikePlugin : PluginBase, INoConnectionRequired
    {
        // Set the environment variable XRMRUN_NO_RESOLVER=1 before starting XrmToolBox to test XrmToolBox's own
        // subfolder resolution alone.
        public static readonly bool OwnResolverOn = Environment.GetEnvironmentVariable("XRMRUN_NO_RESOLVER") != "1";

        static SpikePlugin()
        {
            SelfTest.Start();
            if (!OwnResolverOn) return;
            var dir = Path.Combine(Path.GetDirectoryName(typeof(SpikePlugin).Assembly.Location), "XrmRun");
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var file = Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
        }

        public override IXrmToolBoxPluginControl GetControl() => new SpikeControl();
    }
}
