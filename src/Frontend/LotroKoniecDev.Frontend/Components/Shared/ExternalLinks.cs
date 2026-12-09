namespace LotroKoniecDev.Frontend.Components.Shared;

internal static class ExternalLinks
{
    internal const string Repository = "https://github.com/koniecdev/LotroKoniecDev";

    /// <summary>The README heading "The Patcher (game-side CLI)". No test checks that the heading keeps this name.</summary>
    internal const string PatcherReadme = Repository + "#the-patcher-game-side-cli";

    /// <summary>
    /// A wiki page for translators: the rules change almost daily, and a wiki edit needs no deploy (#1579). Nothing
    /// checks that the wiki still has a page by this name, and GitHub answers a missing page with the wiki home.
    /// </summary>
    internal const string TranslationRulesWiki = Repository + "/wiki/Zasady-t%C5%82umaczenia";

    /// <summary>
    /// The wiki's list of agreed names, until #1369 brings one into the site. Nothing checks that the wiki still has a
    /// page by this name.
    /// </summary>
    internal const string GlossaryWiki = Repository + "/wiki/S%C5%82ownik";

    /// <summary>
    /// A permanent invite: it never expires and has no use limit. A new invite also goes into both links in README.md
    /// (the text link and the banner), which no test checks.
    /// </summary>
    internal const string Discord = "https://discord.gg/sncXwa64Ex";

    internal const string SrodziemieWiki = "https://lotr.fandom.com/pl";
}
