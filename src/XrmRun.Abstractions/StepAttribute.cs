using System;

namespace XrmRun
{
    /// <summary>
    /// Marks a <c>public void Name(Ctx ctx)</c> method of a script as step <paramref name="n"/> (spec 4.4). Steps run in ascending
    /// order; each number is used once.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class StepAttribute : Attribute
    {
        public StepAttribute(int n, string title)
        {
            Number = n;
            Title = title;
        }

        public int Number { get; }
        public string Title { get; }
    }
}
