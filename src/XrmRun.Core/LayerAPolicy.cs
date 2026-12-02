using System;
using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// Layer A for one connection (spec 7.1, 7.3 to 7.5, 9): its environment tag, category grid, switches, run root and bridge
    /// switch. Stored as XML by XrmToolBox, so plain public properties and lists only, and a new instance is empty: start from
    /// <see cref="Defaults"/>.
    /// </summary>
    public sealed class LayerAPolicy
    {
        static readonly Category[] AllCategories = (Category[])Enum.GetValues(typeof(Category));

        public EnvironmentTag Tag { get; set; } = EnvironmentTag.Other;

        /// <summary>False while the tag is only XrmRun's guess (<see cref="EnvironmentTagGuess"/>); true once the user confirmed it.</summary>
        public bool TagConfirmed { get; set; }

        /// <summary>One rule per category. A category with no rule reads as Deny in both columns.</summary>
        public List<CategoryRule> Grid { get; set; } = new List<CategoryRule>();

        public PolicySwitches Manual { get; set; } = new PolicySwitches();
        public PolicySwitches Bridge { get; set; } = new PolicySwitches();

        /// <summary>Whether a bridge run may skip the code guard (spec 7.6). Manual runs are never guarded.</summary>
        public bool UnrestrictedCodeViaBridge { get; set; }

        /// <summary>The folder for run folders (spec 9); empty means the default, <c>&lt;repo root&gt;/.xrmrun/runs</c>.</summary>
        public string RunRoot { get; set; } = string.Empty;

        /// <summary>Whether the connection's bridge accepts requests.</summary>
        public bool BridgeOn { get; set; }

        /// <summary>The Custom API overrides (spec 7.5), one entry per API that has one; an API without an entry inherits the grid.</summary>
        public List<CustomApiOverride> CustomApiOverrides { get; set; } = new List<CustomApiOverride>();

        /// <summary>The policy a connection with this tag starts with (spec 7.4, 7.5), tag not yet confirmed.</summary>
        public static LayerAPolicy Defaults(EnvironmentTag tag)
        {
            var dev = tag == EnvironmentTag.Dev;
            var policy = new LayerAPolicy
            {
                Tag = tag,
                BridgeOn = dev,
                Manual = new PolicySwitches { RunAsAllowed = true, BypassAllowed = true },
                Bridge = new PolicySwitches { RunAsAllowed = false, BypassAllowed = dev }
            };
            // Manual: all Allow; Unknown Deny except on Dev.
            foreach (var category in AllCategories)
                policy.RuleFor(category).Manual = category == Category.Unknown && !dev ? GridValue.Deny : GridValue.Allow;
            // Bridge: Dev the Data preset, Prod read only, the others read, data writes simulated, Custom APIs on approval.
            policy.ApplyPreset(dev ? BridgePreset.Data : BridgePreset.ReadOnly);
            if (!dev && tag != EnvironmentTag.Prod)
            {
                policy.RuleFor(Category.DataWrite).Bridge = GridValue.DryRunOnly;
                policy.RuleFor(Category.CustomAPI).Bridge = GridValue.Approval;
            }
            return policy;
        }

        /// <summary>
        /// The policy a run follows (a copy; this one is left as it is). While the tag is only a guess, the defaults of Other, or of
        /// Prod when Prod is the guess (stricter still), with this policy's run root. Once confirmed, this policy with each cell
        /// that can't hold its value (<see cref="ValuesFor"/>, or no value XrmRun knows) set to Deny, and a category listed twice
        /// set to its strictest value; the same for Custom API overrides (none while the tag is a guess).
        /// </summary>
        /// <param name="fixes">One line per cell set to Deny because it could not hold its value.</param>
        public LayerAPolicy Enforced(out IReadOnlyList<string> fixes)
        {
            var found = new List<string>();
            fixes = found;
            var source = TagConfirmed ? this : Defaults(Tag == EnvironmentTag.Prod ? EnvironmentTag.Prod : EnvironmentTag.Other);
            var enforced = new LayerAPolicy
            {
                Tag = source.Tag,
                TagConfirmed = TagConfirmed,
                Manual = Copy(source.Manual),
                Bridge = Copy(source.Bridge),
                UnrestrictedCodeViaBridge = source.UnrestrictedCodeViaBridge,
                RunRoot = RunRoot ?? string.Empty,
                BridgeOn = source.BridgeOn
            };
            var rules = (source.Grid ?? new List<CategoryRule>()).Where(r => r != null).ToList();
            foreach (var category in AllCategories)
            {
                var rule = enforced.RuleFor(category);
                var mine = rules.Where(r => r.Category == category).ToList();
                if (mine.Count == 0) continue; // no rule: Deny, Deny
                rule.Manual = mine.Select(r => Valid(category, RunMode.Manual, r.Manual, found)).OrderBy(Strictness).First();
                rule.Bridge = mine.Select(r => Valid(category, RunMode.Bridge, r.Bridge, found)).OrderBy(Strictness).First();
            }
            // Overrides the same way: one that can't hold its value counts as Deny, an API listed twice takes its strictest value.
            foreach (var api in (source.CustomApiOverrides ?? new List<CustomApiOverride>()).Where(o => !string.IsNullOrWhiteSpace(o?.UniqueName))
                .GroupBy(o => o.UniqueName.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                enforced.CustomApiOverrides.Add(new CustomApiOverride
                {
                    UniqueName = api.Key,
                    Manual = api.Select(o => Valid(api.Key, RunMode.Manual, o.Manual, found)).OrderBy(Strictness).First(),
                    Bridge = api.Select(o => Valid(api.Key, RunMode.Bridge, o.Bridge, found)).OrderBy(Strictness).First()
                });
            }
            return enforced;
        }

        static int Strictness(ApiOverride value) => value == ApiOverride.Deny ? 0 : value == ApiOverride.Inherit ? 1 : 2;

        static ApiOverride Valid(string api, RunMode mode, ApiOverride value, List<string> fixes)
        {
            if (Enum.IsDefined(typeof(ApiOverride), value)) return value;
            fixes.Add("Layer A: Custom API " + api + " › " + mode + " holds " + value + ", which it can't, so it counts as Deny. Fix it in the APIs tab.");
            return ApiOverride.Deny;
        }

        /// <summary>The override of a Custom API for a kind of run (spec 7.5), matched by unique name without case; Inherit when it has none.</summary>
        public ApiOverride GetOverride(string api, RunMode mode)
        {
            var entry = FindOverride(api);
            if (entry == null) return ApiOverride.Inherit;
            return mode == RunMode.Manual ? entry.Manual : entry.Bridge;
        }

        /// <summary>Sets the override of a Custom API for a kind of run. An API back to Inherit in both columns loses its entry.</summary>
        public void SetOverride(string api, RunMode mode, ApiOverride value)
        {
            if (string.IsNullOrWhiteSpace(api)) throw new ArgumentException("A Custom API needs its unique name.", nameof(api));
            if (CustomApiOverrides == null) CustomApiOverrides = new List<CustomApiOverride>();
            var entry = FindOverride(api);
            if (entry == null) CustomApiOverrides.Add(entry = new CustomApiOverride { UniqueName = api.Trim() });
            if (mode == RunMode.Manual) entry.Manual = value;
            else entry.Bridge = value;
            if (entry.Manual == ApiOverride.Inherit && entry.Bridge == ApiOverride.Inherit) CustomApiOverrides.Remove(entry);
        }

        /// <summary>
        /// Whether an API's overrides can be changed (spec 7.2, 10.5): only once the tag is confirmed (runs follow no override while
        /// it is a guess), and never for an API named like an SDK message (it keeps the SDK category, so an override would do nothing).
        /// </summary>
        public bool CanOverride(CustomApi api) => TagConfirmed && api != null && api.SdkCategory == null;

        /// <summary>The override the APIs tab shows for an API: its stored one when <see cref="CanOverride"/>, else Inherit.</summary>
        public ApiOverride OverrideShown(CustomApi api, RunMode mode) => CanOverride(api) ? GetOverride(api.UniqueName, mode) : ApiOverride.Inherit;

        CustomApiOverride FindOverride(string api) =>
            CustomApiOverrides?.FirstOrDefault(o => o != null && string.Equals(o.UniqueName?.Trim(), api?.Trim(), StringComparison.OrdinalIgnoreCase));

        // Strictest first. DryRun only never sends a real write; Approval sends one once the user approves it.
        static int Strictness(GridValue value) =>
            value == GridValue.Deny ? 0 : value == GridValue.DryRunOnly ? 1 : value == GridValue.Approval ? 2 : 3;

        static GridValue Valid(Category category, RunMode mode, GridValue value, List<string> fixes)
        {
            if (Enum.IsDefined(typeof(GridValue), value) && Refusal(category, mode, value) == null) return value;
            fixes.Add("Layer A: " + category + " › " + mode + " holds " + value + ", which it can't, so it counts as Deny. Fix it in the Policy tab.");
            return GridValue.Deny;
        }

        static PolicySwitches Copy(PolicySwitches switches) => new PolicySwitches
        {
            RunAsAllowed = switches?.RunAsAllowed ?? false,
            BypassAllowed = switches?.BypassAllowed ?? false,
            AllowedUsers = (switches?.AllowedUsers ?? new List<string>()).ToList()
        };

        /// <summary>The grid value for a category and a kind of run: Deny when the grid has no rule for the category.</summary>
        public GridValue Get(Category category, RunMode mode)
        {
            var rule = FindRule(category);
            if (rule == null) return GridValue.Deny;
            return mode == RunMode.Manual ? rule.Manual : rule.Bridge;
        }

        /// <summary>
        /// The values a cell may hold (spec 7.3), in the order Deny, DryRunOnly, Approval, Allow: DryRunOnly only for the categories
        /// that write (all but Read), Approval only in the Bridge column.
        /// </summary>
        public static IReadOnlyList<GridValue> ValuesFor(Category category, RunMode mode) =>
            new[] { GridValue.Deny, GridValue.DryRunOnly, GridValue.Approval, GridValue.Allow }
                .Where(value => Refusal(category, mode, value) == null)
                .ToArray();

        /// <summary>Sets one cell of the grid.</summary>
        /// <exception cref="ArgumentException">The cell can't hold the value (<see cref="ValuesFor"/>).</exception>
        public void Set(Category category, RunMode mode, GridValue value)
        {
            var refusal = Refusal(category, mode, value);
            if (refusal != null) throw new ArgumentException(refusal);
            var rule = RuleFor(category);
            if (mode == RunMode.Manual) rule.Manual = value;
            else rule.Bridge = value;
        }

        static string Refusal(Category category, RunMode mode, GridValue value)
        {
            if (value == GridValue.Approval && mode == RunMode.Manual) return "Approval is for bridge runs only.";
            if (value == GridValue.DryRunOnly && category == Category.Read) return "DryRun only is for categories that write.";
            return null;
        }

        /// <summary>
        /// Spec 7.4: whether setting this cell to <paramref name="value"/> lets bridge runs on a Prod connection do more than read,
        /// so the user is warned that it is at their own risk first. True for a Bridge cell other than Read that the value loosens
        /// beyond Deny; lowering a cell, or any cell on another tag or in the Manual column, needs no warning.
        /// </summary>
        public bool RaisesProdBridge(Category category, RunMode mode, GridValue value) =>
            Tag == EnvironmentTag.Prod && mode == RunMode.Bridge && category != Category.Read && value != GridValue.Deny
            && Strictness(value) > Strictness(Get(category, mode));

        /// <summary>Spec 7.4: whether applying the preset raises a Prod Bridge cell above Read (see the cell overload).</summary>
        public bool RaisesProdBridge(BridgePreset preset) =>
            AllCategories.Any(category => InPreset(preset, category) && RaisesProdBridge(category, RunMode.Bridge, GridValue.Allow));

        /// <summary>
        /// Spec 7.4: whether turning the switch to <paramref name="on"/> lets bridge runs on a Prod connection do more, so the user is
        /// warned that it is at their own risk first, as for a cell. True only when it turns the switch on, on Prod.
        /// </summary>
        public bool RaisesProdBridge(BridgeSwitch setting, bool on) => Tag == EnvironmentTag.Prod && on && !IsOn(setting);

        /// <summary>
        /// Spec 7.4: whether setting a Custom API's override to <paramref name="value"/> lets bridge runs on a Prod connection call it,
        /// so the user is warned first, as for a cell. True only for Allow in the Bridge column, on Prod, when it wasn't Allow yet.
        /// </summary>
        public bool RaisesProdBridge(string api, RunMode mode, ApiOverride value) =>
            Tag == EnvironmentTag.Prod && mode == RunMode.Bridge && value == ApiOverride.Allow && GetOverride(api, mode) != ApiOverride.Allow;

        /// <summary>
        /// Adds a user to the RunAs allowed users of a kind of run (spec 7.5), as the Policy tab does: an email (trimmed) or a
        /// systemuser id (written in its plain lower-case form).
        /// </summary>
        /// <returns>Why the user is refused (empty, not an email or an id, already listed), or null once added.</returns>
        public string AddAllowedUser(RunMode mode, string user)
        {
            var value = user?.Trim() ?? string.Empty;
            if (Guid.TryParse(value, out var id)) value = id.ToString("D");
            else if (value.IndexOf('@') <= 0 || value.EndsWith("@", StringComparison.Ordinal)) return "Name a user by email or by systemuser id.";
            var switches = SwitchesFor(mode);
            if (switches.AllowedUsers.Any(u => LayerACheck.SameUser(u, value))) return user.Trim() + " is already in the list.";
            switches.AllowedUsers.Add(value);
            return null;
        }

        /// <summary>Removes a user from the RunAs allowed users of a kind of run, matched as runs match it (<see cref="LayerACheck.SameUser"/>).</summary>
        public void RemoveAllowedUser(RunMode mode, string user) => SwitchesFor(mode).AllowedUsers.RemoveAll(u => LayerACheck.SameUser(u, user));

        /// <summary>
        /// Spec 7.4: whether removing <paramref name="user"/> lets bridge runs on a Prod connection run as more users, so the user is
        /// warned first, as for a cell: an empty list lets RunAs name any user. True only for the last Bridge user, on Prod, with RunAs
        /// on for bridge runs.
        /// </summary>
        public bool RaisesProdBridgeByRemoving(RunMode mode, string user)
        {
            if (Tag != EnvironmentTag.Prod || mode != RunMode.Bridge || !IsOn(BridgeSwitch.RunAs)) return false;
            var users = (Bridge.AllowedUsers ?? new List<string>()).Where(u => !string.IsNullOrWhiteSpace(u)).ToList();
            return users.Count > 0 && users.All(u => LayerACheck.SameUser(u, user));
        }

        // The switches of a kind of run, with their list, made when a settings file lacks them.
        PolicySwitches SwitchesFor(RunMode mode)
        {
            var switches = mode == RunMode.Manual ? Manual = Manual ?? new PolicySwitches() : Bridge = Bridge ?? new PolicySwitches();
            if (switches.AllowedUsers == null) switches.AllowedUsers = new List<string>();
            return switches;
        }

        /// <summary>Whether a Bridge switch is on.</summary>
        public bool IsOn(BridgeSwitch setting)
        {
            switch (setting)
            {
                case BridgeSwitch.RunAs: return Bridge?.RunAsAllowed ?? false;
                case BridgeSwitch.Bypass: return Bridge?.BypassAllowed ?? false;
                case BridgeSwitch.UnrestrictedCode: return UnrestrictedCodeViaBridge;
                case BridgeSwitch.BridgeOn: return BridgeOn;
                default: throw new ArgumentOutOfRangeException(nameof(setting));
            }
        }

        /// <summary>Turns a Bridge switch on or off; the Manual switches stay as they were.</summary>
        public void Set(BridgeSwitch setting, bool on)
        {
            if (Bridge == null) Bridge = new PolicySwitches();
            switch (setting)
            {
                case BridgeSwitch.RunAs: Bridge.RunAsAllowed = on; break;
                case BridgeSwitch.Bypass: Bridge.BypassAllowed = on; break;
                case BridgeSwitch.UnrestrictedCode: UnrestrictedCodeViaBridge = on; break;
                case BridgeSwitch.BridgeOn: BridgeOn = on; break;
                default: throw new ArgumentOutOfRangeException(nameof(setting));
            }
        }

        /// <summary>
        /// The policy once the user confirms the tag in the Policy tab (spec 7.4). The tag it already has, once confirmed, keeps the
        /// policy as it is (this one is returned). Otherwise, the guessed tag confirmed or a tag changed, it starts from that tag's
        /// defaults, grid and switches included and no Custom API override, keeping the run root; this policy is left as it is.
        /// </summary>
        public LayerAPolicy ConfirmedAs(EnvironmentTag tag)
        {
            if (TagConfirmed && tag == Tag) return this;
            var confirmed = Defaults(tag);
            confirmed.TagConfirmed = true;
            confirmed.RunRoot = RunRoot ?? string.Empty;
            return confirmed;
        }

        /// <summary>Fills the Bridge column with the preset (spec 7.3); the Manual column stays as it was.</summary>
        public void ApplyPreset(BridgePreset preset)
        {
            foreach (var category in AllCategories)
                RuleFor(category).Bridge = InPreset(preset, category) ? GridValue.Allow : GridValue.Deny;
        }

        static bool InPreset(BridgePreset preset, Category category)
        {
            switch (preset)
            {
                case BridgePreset.ReadOnly: return category == Category.Read;
                case BridgePreset.Data: return category == Category.Read || category == Category.DataWrite || category == Category.CustomAPI;
                case BridgePreset.Metadata: return category == Category.Read || category == Category.MetadataWrite || category == Category.Solution;
                case BridgePreset.Full: return category != Category.Unknown;
                default: return false;
            }
        }

        CategoryRule FindRule(Category category) => Grid?.FirstOrDefault(r => r != null && r.Category == category);

        // The category's rule, added (Deny, Deny) when the grid lacks it.
        CategoryRule RuleFor(Category category)
        {
            if (Grid == null) Grid = new List<CategoryRule>();
            var rule = FindRule(category);
            if (rule == null) Grid.Add(rule = new CategoryRule { Category = category, Manual = GridValue.Deny, Bridge = GridValue.Deny });
            return rule;
        }
    }
}
