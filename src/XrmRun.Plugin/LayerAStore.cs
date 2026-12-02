using System;
using XrmRun.Core;
using XrmToolBox.Extensibility;

namespace XrmRun.Plugin
{
    /// <summary>
    /// Loads and saves the <see cref="LayerASettings"/> of one XrmToolBox connection (spec 11) through SettingsManager, under the
    /// name of the connection id XrmToolBox handed over (never a clone's id).
    /// </summary>
    static class LayerAStore
    {
        public static LayerASettings Load(Guid connectionId) =>
            SettingsManager.Instance.TryLoad(typeof(XrmRunPlugin), out LayerASettings settings, connectionId.ToString()) && settings != null ? settings : new LayerASettings();

        public static void Save(Guid connectionId, LayerASettings settings) => SettingsManager.Instance.Save(typeof(XrmRunPlugin), settings, connectionId.ToString());
    }
}
