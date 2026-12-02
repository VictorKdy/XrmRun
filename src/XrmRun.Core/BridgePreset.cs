namespace XrmRun.Core
{
    /// <summary>
    /// A ready-made Bridge column of the category grid (spec 7.3). Each one allows the categories it names and denies the rest;
    /// Unknown stays denied in every preset, Full included.
    /// </summary>
    public enum BridgePreset
    {
        /// <summary>Read.</summary>
        ReadOnly,
        /// <summary>Read, DataWrite, CustomAPI.</summary>
        Data,
        /// <summary>Read, MetadataWrite, Solution.</summary>
        Metadata,
        /// <summary>Every category but Unknown.</summary>
        Full
    }
}
