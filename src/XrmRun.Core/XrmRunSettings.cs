using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace XrmRun.Core
{
    /// <summary>
    /// The user's XrmRun settings (spec 11), changed in the Settings window: the repo folder, the CSV separator, the editor, the
    /// TargetEnv of a new script and the message overrides, global to the user; also the session's files and the panes' sizes,
    /// which the tool window keeps. XrmToolBox's SettingsManager saves them as XML outside
    /// the repo, so plain public properties only, no dictionaries; a file saved before a property existed still loads with its default.
    /// </summary>
    public sealed class XrmRunSettings
    {
        public const int DefaultFontSize = 10, MinFontSize = 6, MaxFontSize = 36;
        public const int DefaultTabWidth = 4, MinTabWidth = 1, MaxTabWidth = 16;

        /// <summary>The categories a message override can give: CustomAPI comes only from the connection's customapi table.</summary>
        public static readonly IReadOnlyList<Category> OverrideCategories = new[] { Category.Read, Category.DataWrite, Category.MetadataWrite, Category.Solution, Category.Unknown };

        static readonly Regex MessageName = new Regex("^[A-Za-z0-9_]+$");

        /// <summary>The repo the scripts live in; run folders go to <c>.xrmrun\runs</c> inside it. Null until the user picks one.</summary>
        public string RepoRoot { get; set; }

        /// <summary>The folder the Explorer shows, from the repo root (<see cref="Core.ScriptsRoot"/>); empty for the repo root.</summary>
        public string ScriptsRoot { get; set; } = string.Empty;

        /// <summary>The folder the Explorer shows: the scripts root under the repo root; null without a repo root.</summary>
        public string ScriptsFolder => Core.ScriptsRoot.Resolve(RepoRoot, ScriptsRoot);

        /// <summary>The separator ctx.Csv writes (<see cref="CsvSeparators.Of"/>).</summary>
        public CsvSeparatorChoice CsvSeparator { get; set; } = CsvSeparatorChoice.WindowsListSeparator;

        /// <summary>The editor's font size in points; <see cref="EditorFontSizeInUse"/> is what the editor shows.</summary>
        public int EditorFontSize { get; set; } = DefaultFontSize;

        /// <summary>How many spaces the Tab key inserts in the editor; <see cref="TabWidthInUse"/> is what the editor uses.</summary>
        public int TabWidth { get; set; } = DefaultTabWidth;

        /// <summary>The TargetEnv a new script starts with.</summary>
        public string NewScriptTargetEnv { get; set; } = "dev";

        /// <summary>The message overrides, one per message, in the order they were set.</summary>
        public List<MessageOverride> SdkMessageOverrides { get; set; } = new List<MessageOverride>();

        /// <summary>The files of the script tabs open when XrmRun last saved them, in tab order; the next session reopens them (spec 10.4).</summary>
        public List<string> OpenScripts { get; set; } = new List<string>();

        /// <summary>The file of the tab shown then; null when it was a buffer never saved.</summary>
        public string ShownScript { get; set; }

        /// <summary>Records the debug traces (spec 10.10): slow clicks and UI thread stalls, in a file per session. Off by default.</summary>
        public bool DebugTraces { get; set; }

        /// <summary>The size and fold state of the Explorer, the side pane and the log (spec 10.1), one for every script tab.</summary>
        public PaneLayout Panes { get; set; } = new PaneLayout();

        /// <summary>The saved font size, or the default when a hand-edited file holds one out of range.</summary>
        public int EditorFontSizeInUse => EditorFontSize >= MinFontSize && EditorFontSize <= MaxFontSize ? EditorFontSize : DefaultFontSize;

        /// <summary>The saved tab width, or the default when a hand-edited file holds one out of range.</summary>
        public int TabWidthInUse => TabWidth >= MinTabWidth && TabWidth <= MaxTabWidth ? TabWidth : DefaultTabWidth;

        /// <summary>The overrides as a run looks them up, fixed at the time of the call.</summary>
        public MessageOverrides Overrides() => new MessageOverrides(SdkMessageOverrides);

        /// <summary>The category the user gave this message; null when it has no override.</summary>
        public Category? OverrideOf(string message) => Overrides().Of(message);

        /// <summary>
        /// Gives a message a category, or takes its override away with null (Reset). An override equal to the message's default is
        /// dropped, so the list only holds real changes.
        /// </summary>
        /// <exception cref="ArgumentException">The name fails <see cref="CheckMessageName"/>, or the category is CustomAPI.</exception>
        public void SetOverride(string message, Category? category)
        {
            var error = CheckMessageName(message);
            if (error != null) throw new ArgumentException(error, nameof(message));
            if (category != null && !OverrideCategories.Contains(category.Value)) throw new ArgumentException("Only the connection's customapi table makes a message a Custom API.", nameof(category));
            var name = ListedName(message);
            SdkMessageOverrides.RemoveAll(o => string.Equals(o?.Message?.Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (category != null && category != DefaultOf(name)) SdkMessageOverrides.Add(new MessageOverride { Message = name, Category = category.Value });
        }

        /// <summary>
        /// True when giving the message <paramref name="category"/> (null: its default again) loosens it compared with what it is now
        /// (<see cref="MessageClassifier.Loosens"/>): the Settings window then asks first.
        /// </summary>
        public bool Loosens(string message, Category? category)
        {
            var now = OverrideOf(message) ?? DefaultOf(message);
            return MessageClassifier.Loosens(now, category ?? DefaultOf(message));
        }

        /// <summary>The question the Settings window asks before a change that <see cref="Loosens"/> a message.</summary>
        public string LoosenQuestion(string message, Category? category)
        {
            var name = ListedName(message);
            var to = category ?? DefaultOf(name);
            return name + " goes from " + PolicyLabels.Of(OverrideOf(name) ?? DefaultOf(name)) + " to " + PolicyLabels.Of(to) + ". Runs then send it wherever "
                + PolicyLabels.Of(to) + " is allowed" + (to == Category.Read ? ", in DryRun too" : "") + ". Go on?";
        }

        // A listed message as the table spells it, however it was typed; any other name trimmed.
        static string ListedName(string message) =>
            MessageClassifier.DefaultMessages.FirstOrDefault(m => string.Equals(m, message?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? message?.Trim();

        /// <summary>The category the tool gives a message without an override: Unknown for a name it does not list.</summary>
        public static Category DefaultOf(string message) => MessageClassifier.Classify(message?.Trim());

        /// <summary>Why a typed message name can't take an override, or null when it can (spaces around it are ignored).</summary>
        public static string CheckMessageName(string typed)
        {
            var name = typed?.Trim() ?? string.Empty;
            if (name.Length == 0) return "Type a message name.";
            if (!MessageName.IsMatch(name)) return "A message name has only letters, digits and underscores.";
            if (!MessageClassifier.CanOverride(name)) return name + " takes the category of the requests it carries. It can't be changed.";
            return null;
        }
    }
}
