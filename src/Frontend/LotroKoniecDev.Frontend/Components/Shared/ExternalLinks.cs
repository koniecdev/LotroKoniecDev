namespace LotroKoniecDev.Frontend.Components.Shared;

internal static class ExternalLinks
{
    internal const string Repository = "https://github.com/koniecdev/LotroKoniecDev";

    /// <summary>
    /// A wiki page for translators: the rules change almost daily, and a wiki edit needs no deploy (#1579). Nothing
    /// checks that the wiki still has a page by this name, and GitHub answers a missing page with the wiki home.
    /// </summary>
    internal const string TranslationRulesWiki = Repository + "/wiki/Zasady-t%C5%82umaczenia";

    /// <summary>
    /// The wiki's list of agreed names, for a visitor, who cannot open the glossary page, and for the terms still being
    /// agreed (spec 0024). Nothing checks that the wiki still has a page by this name.
    /// </summary>
    internal const string GlossaryWiki = Repository + "/wiki/S%C5%82ownik";

    /// <summary>
    /// A permanent invite: it never expires and has no use limit. A new invite also goes into both links in README.md
    /// (the text link and the banner), which no test checks.
    /// </summary>
    internal const string Discord = "https://discord.gg/sncXwa64Ex";

    internal const string SrodziemieWiki = "https://lotr.fandom.com/pl";

    /// <summary>
    /// The project whose files the catalog is built from. The footer names it on every page (spec 0008).
    /// </summary>
    internal const string LotroCompanion = "https://github.com/LotroCompanion/lotro-companion";
}
