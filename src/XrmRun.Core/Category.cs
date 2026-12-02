namespace XrmRun.Core
{
    /// <summary>The class a Dataverse request falls in (spec 7.2). Layer A gives each one a Manual and a Bridge value.</summary>
    public enum Category
    {
        Read,
        DataWrite,
        MetadataWrite,
        Solution,
        CustomAPI,
        /// <summary>Anything the table does not place, or places here on purpose: denied by default.</summary>
        Unknown
    }
}
