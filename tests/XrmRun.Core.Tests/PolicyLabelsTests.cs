using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // The Policy tab's row and value names, which the spec 7.3 Unblock line also uses.
    public class PolicyLabelsTests
    {
        [Theory]
        [InlineData(Category.Read, "Read")]
        [InlineData(Category.DataWrite, "Data write")]
        [InlineData(Category.MetadataWrite, "Metadata write")]
        [InlineData(Category.Solution, "Solution / publish")]
        [InlineData(Category.CustomAPI, "Custom API")]
        [InlineData(Category.Unknown, "Unknown message")]
        public void Each_category_has_its_row_name(Category category, string label)
        {
            Assert.Equal(label, PolicyLabels.Of(category));
        }

        [Theory]
        [InlineData(GridValue.Deny, "Deny")]
        [InlineData(GridValue.DryRunOnly, "DryRun only")]
        [InlineData(GridValue.Approval, "Approval")]
        [InlineData(GridValue.Allow, "Allow")]
        public void Each_grid_value_has_its_name(GridValue value, string label)
        {
            Assert.Equal(label, PolicyLabels.Of(value));
        }
    }
}
