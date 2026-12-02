using System.Drawing;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    // Spec 10.7: the connection bar's colour per environment tag, from the prototype (Dev blue, UAT violet, Prod red). The prototype
    // has no Sandbox or Other colour: Sandbox is teal, Other grey.
    static class TagColors
    {
        public static readonly Color ProdBanner = Color.FromArgb(0x9b, 0x1c, 0x1c);

        public static Color Of(EnvironmentTag tag)
        {
            switch (tag)
            {
                case EnvironmentTag.Dev: return Color.FromArgb(0x1d, 0x2b, 0xd8);
                case EnvironmentTag.UAT: return Color.FromArgb(0x7a, 0x3f, 0xd1);
                case EnvironmentTag.Sandbox: return Color.FromArgb(0x0f, 0x76, 0x6e);
                case EnvironmentTag.Prod: return Color.FromArgb(0xd0, 0x30, 0x2f);
                default: return Color.FromArgb(0x5b, 0x5e, 0x6b);
            }
        }
    }
}
