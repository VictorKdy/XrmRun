namespace XrmRun.Core
{
    /// <summary>One row of the category grid (spec 7.3): a category's Manual and Bridge values. Stored as XML, so plain properties.</summary>
    public sealed class CategoryRule
    {
        public Category Category { get; set; }
        public GridValue Manual { get; set; }
        public GridValue Bridge { get; set; }
    }
}
