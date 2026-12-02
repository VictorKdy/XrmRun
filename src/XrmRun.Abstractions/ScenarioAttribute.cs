using System;

namespace XrmRun
{
    /// <summary>
    /// A scenario of the script (spec 4.6): a name, then <c>Name=value</c> overrides of its <c>@param</c> consts, such as
    /// <c>[Scenario("Outlook", "Target=Outlook", "TimeoutSec=300")]</c>. A run picks one, or runs them all in turn; XrmRun writes its
    /// values into the copy it compiles, never into the file. A scenario can't set a <c>@host</c> const.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public sealed class ScenarioAttribute : Attribute
    {
        /// <param name="name">The scenario's name, unique in the script.</param>
        /// <param name="values">Each <c>Name=value</c>: a <c>@param</c> const and the value it takes in this scenario.</param>
        public ScenarioAttribute(string name, params string[] values)
        {
            Name = name;
            Values = values ?? new string[0];
        }

        public string Name { get; }
        public string[] Values { get; }
    }
}
