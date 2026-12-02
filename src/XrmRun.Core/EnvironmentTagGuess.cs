using System;
using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// Spec 7.4: the tag XrmRun suggests for a connection until the user confirms one. Each word of the URL's host name and of the
    /// XrmToolBox highlighting text (split on anything but letters and digits, trailing digits dropped: <c>dev2</c> reads as
    /// <c>dev</c>) may name a tag. When words disagree, the strictest tag wins (Prod, then UAT, then Sandbox, then Dev). With no
    /// such word the guess is Other, never Prod or Dev: a guess never loosens the defaults on its own, and the user confirms it.
    /// </summary>
    public static class EnvironmentTagGuess
    {
        static readonly Dictionary<string, EnvironmentTag> Words = new Dictionary<string, EnvironmentTag>(StringComparer.OrdinalIgnoreCase)
        {
            { "dev", EnvironmentTag.Dev }, { "develop", EnvironmentTag.Dev }, { "development", EnvironmentTag.Dev },
            { "uat", EnvironmentTag.UAT }, { "test", EnvironmentTag.UAT }, { "tst", EnvironmentTag.UAT }, { "qa", EnvironmentTag.UAT },
            { "stage", EnvironmentTag.UAT }, { "staging", EnvironmentTag.UAT }, { "preprod", EnvironmentTag.UAT },
            { "sandbox", EnvironmentTag.Sandbox }, { "sbx", EnvironmentTag.Sandbox },
            { "prod", EnvironmentTag.Prod }, { "prd", EnvironmentTag.Prod }, { "production", EnvironmentTag.Prod }, { "live", EnvironmentTag.Prod }
        };

        // Strictest first.
        static readonly EnvironmentTag[] Strictness = { EnvironmentTag.Prod, EnvironmentTag.UAT, EnvironmentTag.Sandbox, EnvironmentTag.Dev };

        /// <param name="url">The connection's web address; only its host name counts. Null or not a URL: no hint.</param>
        /// <param name="highlightText">The XrmToolBox environment highlighting text of the connection; null when it has none.</param>
        public static EnvironmentTag Guess(string url, string highlightText)
        {
            var found = new HashSet<EnvironmentTag>();
            foreach (var word in WordsOf(HostOf(url)).Concat(WordsOf(highlightText)))
                if (Words.TryGetValue(word, out var tag)) found.Add(tag);
            foreach (var tag in Strictness)
                if (found.Contains(tag)) return tag;
            return EnvironmentTag.Other;
        }

        static string HostOf(string url) =>
            Uri.TryCreate(url ?? "", UriKind.Absolute, out var uri) ? uri.Host : null;

        static IEnumerable<string> WordsOf(string text) =>
            new string((text ?? "").Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(word => word.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'));
    }
}
