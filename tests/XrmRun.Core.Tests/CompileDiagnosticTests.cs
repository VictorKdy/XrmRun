using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 4.2, 6.1: a compile error names its line and, in an included file, the file.
    public class CompileDiagnosticTests
    {
        [Fact]
        public void An_error_in_the_script_reads_code_line_column_and_message()
        {
            var error = new CompileDiagnostic("CS1002", 7, 20, "; expected");

            Assert.Null(error.File);
            Assert.Equal("CS1002 (7,20): ; expected", error.ToString());
        }

        [Fact]
        public void An_error_in_an_included_file_names_the_file_before_its_line()
        {
            var error = new CompileDiagnostic("CS0103", 3, 9, "The name 'missing' does not exist in the current context", "helpers/Finders.cs");

            Assert.Equal("CS0103 helpers/Finders.cs (3,9): The name 'missing' does not exist in the current context", error.ToString());
        }

        [Fact]
        public void An_empty_file_counts_as_the_script()
        {
            Assert.Null(new CompileDiagnostic("XR0004", 1, 1, "x", "").File);
        }
    }
}
